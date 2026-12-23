using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Inspects and maintains the repository root .gitignore file: lists lines and patterns, adds new patterns without
/// duplicates, removes patterns, and checks which paths are ignored using git check-ignore.
/// </summary>
public sealed partial class VcsIgnoreManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.ignore.manage";

    private static readonly string[] Actions = ["list", "add", "remove", "check"];

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsIgnoreManageCapability() : this(new GitRunner())
    {
    }

    internal VcsIgnoreManageCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the .gitignore management capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage .gitignore",
        Description =
            "Inspects the repository root .gitignore, adds or removes ignore patterns deterministically (deduplicated, newline-safe), " +
            "and checks whether given paths are ignored and by which rule via git check-ignore.",
        Tags = ["vcs", "git", "gitignore", "ignore", "hygiene", "write"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["gitignore"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.FileSystemWrite, AioPermission.GitRead, AioPermission.ProcessExecution],
        Skills = ["vcs-gitignore", "vcs-repository-hygiene", "vcs-safety-and-recovery"],
        Requires = [VcsRepositoryInspectCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["list", "add", "remove", "check"], "description": "Operation to perform." },
                "patterns": {
                  "oneOf": [
                    { "type": "string" },
                    { "type": "array", "items": { "type": "string" } }
                  ],
                  "description": "Ignore patterns for add/remove (one per line, e.g. node_modules/, .env, *.log)."
                },
                "paths": {
                  "oneOf": [
                    { "type": "string" },
                    { "type": "array", "items": { "type": "string" } }
                  ],
                  "description": "Repository-relative paths to test for action=check."
                }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested .gitignore operation.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        IReadOnlyList<string> rawPatterns;
        IReadOnlyList<string> rawPaths;
        try
        {
            var rawAction = CapabilityArguments.GetRequiredString(invocation.Arguments, "action");
            action = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            rawPatterns = CapabilityArguments.GetOptionalStringList(invocation.Arguments, "patterns");
            rawPaths = CapabilityArguments.GetOptionalStringList(invocation.Arguments, "paths");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var (repository, failure) = await GitRepositoryResolver.ResolveAsync(invocation.Services, _git, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var repo = repository!;
        var gitignorePath = Path.Combine(repo.Root, ".gitignore");
        switch (action)
        {
            case "list":
                return await ListAsync(repo, gitignorePath, cancellationToken).ConfigureAwait(false);
            case "add":
            {
                var validation = ValidatePatterns(rawPatterns);
                if (validation.Error is not null)
                {
                    return CapabilityResult.Fail(validation.Error, "invalid_arguments");
                }

                return await AddAsync(repo, gitignorePath, validation.Patterns, cancellationToken).ConfigureAwait(false);
            }
            case "remove":
            {
                var validation = ValidatePatterns(rawPatterns);
                if (validation.Error is not null)
                {
                    return CapabilityResult.Fail(validation.Error, "invalid_arguments");
                }

                return await RemoveAsync(repo, gitignorePath, validation.Patterns, cancellationToken).ConfigureAwait(false);
            }
            case "check":
                return await CheckAsync(repo, rawPaths, cancellationToken).ConfigureAwait(false);
            default:
                return CapabilityResult.Fail($"Unsupported .gitignore action '{action}'.", "invalid_arguments");
        }
    }

    private static async Task<CapabilityResult> ListAsync(GitRepository repo, string gitignorePath, CancellationToken cancellationToken)
    {
        var text = File.Exists(gitignorePath) ? await File.ReadAllTextAsync(gitignorePath, cancellationToken).ConfigureAwait(false) : string.Empty;
        var lines = BuildLines(text);
        return JsonOutput.Ok(new
        {
            action = "list",
            path = ".gitignore",
            exists = File.Exists(gitignorePath),
            lineCount = lines.Count,
            patternCount = lines.Count(line => line.Kind == "pattern"),
            patterns = lines.Where(line => line.Kind == "pattern").Select(line => line.Text).ToList(),
            lines
        });
    }

    private static async Task<CapabilityResult> AddAsync(
        GitRepository repo,
        string gitignorePath,
        IReadOnlyList<string> patterns,
        CancellationToken cancellationToken)
    {
        var text = File.Exists(gitignorePath) ? await File.ReadAllTextAsync(gitignorePath, cancellationToken).ConfigureAwait(false) : string.Empty;
        var existing = new HashSet<string>(
            text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0),
            StringComparer.Ordinal);
        var added = new List<string>();
        var alreadyPresent = new List<string>();
        var builder = new StringBuilder(text);
        if (builder.Length > 0 && builder[^1] != '\n')
        {
            builder.Append('\n');
        }

        foreach (var pattern in patterns)
        {
            if (existing.Contains(pattern))
            {
                alreadyPresent.Add(pattern);
                continue;
            }

            builder.Append(pattern).Append('\n');
            existing.Add(pattern);
            added.Add(pattern);
        }

        if (added.Count > 0)
        {
            await WriteTextAsync(repo.Root, gitignorePath, builder.ToString(), cancellationToken).ConfigureAwait(false);
        }

        var verified = File.Exists(gitignorePath);
        var verifyText = verified ? await File.ReadAllTextAsync(gitignorePath, cancellationToken).ConfigureAwait(false) : string.Empty;
        var allPresent = patterns.All(pattern => verifyText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Any(line => line.Trim() == pattern));
        return JsonOutput.Ok(new
        {
            action = "add",
            path = ".gitignore",
            added,
            alreadyPresent,
            patterns,
            verification = new { fileExists = verified, allPatternsPresent = allPresent, verified = verified && allPresent }
        });
    }

    private static async Task<CapabilityResult> RemoveAsync(
        GitRepository repo,
        string gitignorePath,
        IReadOnlyList<string> patterns,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(gitignorePath))
        {
            return JsonOutput.Ok(new
            {
                action = "remove",
                path = ".gitignore",
                removed = Array.Empty<string>(),
                notFound = patterns,
                verification = new { fileExists = false, removed = true }
            });
        }

        var original = await File.ReadAllTextAsync(gitignorePath, cancellationToken).ConfigureAwait(false);
        var newline = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var targetSet = new HashSet<string>(patterns, StringComparer.Ordinal);
        var kept = new List<string>();
        var removed = new List<string>();
        foreach (var line in original.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0 && targetSet.Contains(trimmed))
            {
                if (!removed.Contains(trimmed, StringComparer.Ordinal))
                {
                    removed.Add(trimmed);
                }

                continue;
            }

            kept.Add(line);
        }

        var updated = string.Join(newline, kept);
        if (updated.Length > 0 && !updated.EndsWith(newline, StringComparison.Ordinal))
        {
            updated += newline;
        }

        var changed = !string.Equals(original, updated, StringComparison.Ordinal);
        if (changed)
        {
            await WriteTextAsync(repo.Root, gitignorePath, updated, cancellationToken).ConfigureAwait(false);
        }

        var verifyText = await File.ReadAllTextAsync(gitignorePath, cancellationToken).ConfigureAwait(false);
        var remaining = verifyText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => line.Trim()).ToHashSet(StringComparer.Ordinal);
        var allRemoved = removed.All(pattern => !remaining.Contains(pattern));
        return JsonOutput.Ok(new
        {
            action = "remove",
            path = ".gitignore",
            removed,
            notFound = patterns.Where(pattern => !removed.Contains(pattern, StringComparer.Ordinal)).ToList(),
            changed,
            verification = new { allRemoved, verified = allRemoved }
        });
    }

    private async Task<CapabilityResult> CheckAsync(GitRepository repo, IReadOnlyList<string> rawPaths, CancellationToken cancellationToken)
    {
        if (rawPaths.Count == 0)
        {
            return CapabilityResult.Fail("Argument 'paths' is required for action=check.", "invalid_arguments");
        }

        IReadOnlyList<string> paths;
        try
        {
            paths = RepoPath.ResolveRepositoryPaths(repo.Root, rawPaths, "paths");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var outcome = await _git.RunAsync(repo.Root, ["check-ignore", "-v", "--no-index", "--", .. paths], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Started)
        {
            return GitErrors.GitUnavailable(outcome);
        }

        if (outcome.ExitCode != 0 && outcome.ExitCode != 1)
        {
            return GitErrors.CommandFailed(outcome, "gitignore_check_failed");
        }

        var matches = new Dictionary<string, (string Source, int Line, string Pattern)>(StringComparer.Ordinal);
        foreach (var line in GitRunner.Lines(outcome.StandardOutput))
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0)
            {
                continue;
            }

            var location = line[..tab];
            var path = line[(tab + 1)..];
            var secondColon = location.LastIndexOf(':');
            var firstColon = secondColon > 0 ? location.LastIndexOf(':', secondColon - 1) : -1;
            if (firstColon <= 0 || secondColon <= 0)
            {
                continue;
            }

            var source = location[..firstColon];
            var lineText = location[(firstColon + 1)..secondColon];
            var pattern = location[(secondColon + 1)..];
            _ = int.TryParse(lineText, out var lineNumber);
            matches[path] = (source, lineNumber, pattern);
        }

        var results = paths.Select(path =>
        {
            var ignored = matches.TryGetValue(path, out var match);
            return new
            {
                path,
                ignored,
                source = ignored ? match.Source : null,
                line = ignored ? (int?)match.Line : null,
                pattern = ignored ? match.Pattern : null
            };
        }).ToList();

        return JsonOutput.Ok(new
        {
            action = "check",
            results,
            ignoredCount = results.Count(result => result.ignored),
            notIgnoredCount = results.Count(result => !result.ignored)
        });
    }

    private static (IReadOnlyList<string> Patterns, string? Error) ValidatePatterns(IReadOnlyList<string> rawPatterns)
    {
        if (rawPatterns.Count == 0)
        {
            return ([], "Argument 'patterns' is required and must contain at least one ignore pattern.");
        }

        var patterns = new List<string>();
        foreach (var raw in rawPatterns)
        {
            var pattern = raw.Trim();
            if (pattern.Length == 0)
            {
                return ([], "Ignore patterns must not be blank.");
            }

            if (pattern.Contains('\n') || pattern.Contains('\r') || pattern.Contains('\0'))
            {
                return ([], $"Ignore pattern '{pattern}' must not contain newline or control characters.");
            }

            if (pattern.StartsWith('#'))
            {
                return ([], $"Ignore pattern '{pattern}' must not start with '#'; that would be a comment in .gitignore.");
            }

            if (pattern.Length > 500)
            {
                return ([], "Ignore patterns must be 500 characters or fewer.");
            }

            patterns.Add(pattern);
        }

        return (patterns.Distinct(StringComparer.Ordinal).ToList(), null);
    }

    private static async Task WriteTextAsync(string repoRoot, string fullPath, string content, CancellationToken cancellationToken)
    {
        if (!RepoPath.IsWithinRoot(repoRoot, fullPath))
        {
            throw new ArgumentException("The target file is outside the repository root.");
        }

        await File.WriteAllTextAsync(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);
    }

    private static List<GitignoreLine> BuildLines(string text)
    {
        var lines = new List<GitignoreLine>();
        var rawLines = text.Length == 0 ? [] : text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var index = 0; index < rawLines.Length; index++)
        {
            var raw = rawLines[index];
            if (index == rawLines.Length - 1 && raw.Length == 0 && text.EndsWith('\n'))
            {
                break;
            }

            var trimmed = raw.Trim();
            var kind = trimmed.Length == 0 ? "blank" : trimmed.StartsWith('#') ? "comment" : "pattern";
            lines.Add(new GitignoreLine(index + 1, raw, kind));
        }

        return lines;
    }
}

/// <summary>One line of a .gitignore file.</summary>
internal sealed record GitignoreLine(int LineNumber, string Text, string Kind);
