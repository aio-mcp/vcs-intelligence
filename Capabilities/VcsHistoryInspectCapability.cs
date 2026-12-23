using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Inspects repository history: bounded commit logs with authors, dates, parents and refs,
/// and detailed commit views with changed files and an optional bounded patch. Read-only.
/// </summary>
public sealed class VcsHistoryInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.history.inspect";

    private static readonly string[] Actions = ["log", "show"];

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsHistoryInspectCapability() : this(new GitRunner())
    {
    }

    internal VcsHistoryInspectCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the history inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect Git History",
        Description =
            "Reads recent commits (log) or one commit in detail (show) with structured metadata, parents, refs, changed files, " +
            "line statistics and an optional size-limited patch. Supports filtering log by revision and path.",
        Tags = ["vcs", "git", "history", "log", "commit", "blame", "inspect", "read"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["history"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.ProcessExecution],
        Skills = ["vcs-git-fundamentals", "vcs-code-review", "vcs-release-management"],
        Requires = [VcsDiffInspectCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {
                "action": {
                  "type": "string",
                  "enum": ["log", "show"],
                  "description": "log lists commits (default); show returns one commit in detail."
                },
                "limit": { "type": "integer", "minimum": 1, "maximum": 200, "description": "For log: maximum commits returned. Defaults to 20." },
                "ref": { "type": "string", "description": "For log: optional revision or branch to start from." },
                "path": { "type": "string", "description": "For log: optional repository-relative path to restrict history to." },
                "commit": { "type": "string", "description": "For show: commit or revision to inspect." },
                "include_patch": { "type": "boolean", "description": "For show: include unified patch vs first parent. Defaults to false." },
                "max_patch_chars": { "type": "integer", "minimum": 1000, "maximum": 500000, "description": "For show: maximum patch characters. Defaults to 100000." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested history inspection.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int limit;
        string? refName;
        string? path;
        string? commit;
        bool includePatch;
        int maxPatchChars;
        try
        {
            action = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "action", "log", Actions);
            limit = CapabilityArguments.GetOptionalInt(invocation.Arguments, "limit", 20, 1, 200);
            refName = CapabilityArguments.GetOptionalString(invocation.Arguments, "ref")?.Trim();
            path = CapabilityArguments.GetOptionalString(invocation.Arguments, "path")?.Trim();
            commit = CapabilityArguments.GetOptionalString(invocation.Arguments, "commit")?.Trim();
            includePatch = CapabilityArguments.GetOptionalBool(invocation.Arguments, "include_patch", false);
            maxPatchChars = CapabilityArguments.GetOptionalInt(invocation.Arguments, "max_patch_chars", 100_000, 1_000, 500_000);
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
        return action == "show"
            ? await ShowAsync(repo, commit, includePatch, maxPatchChars, cancellationToken).ConfigureAwait(false)
            : await LogAsync(repo, limit, refName, path, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CapabilityResult> LogAsync(GitRepository repo, int limit, string? refName, string? path, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(refName))
        {
            var refError = GitRefValidator.ValidateRevision(refName, "ref");
            if (refError is not null)
            {
                return CapabilityResult.Fail(refError, "invalid_arguments");
            }
        }

        string? resolvedPath = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            try
            {
                resolvedPath = RepoPath.ResolveRepositoryPath(repo.Root, path, "path");
            }
            catch (ArgumentException ex)
            {
                return CapabilityResult.Fail(ex.Message, "invalid_arguments");
            }
        }

        var args = new List<string>
        {
            "log",
            $"-n{limit}",
            "--date=iso-strict",
            "--format=%H%x1f%h%x1f%an%x1f%ae%x1f%aI%x1f%P%x1f%D%x1f%s%x1f%b%x1e"
        };
        if (!string.IsNullOrWhiteSpace(refName))
        {
            args.Add(refName);
        }

        if (resolvedPath is not null)
        {
            args.Add("--");
            args.Add(resolvedPath);
        }

        var outcome = await _git.RunAsync(repo.Root, args, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            var error = GitRunner.DescribeFailure(outcome);
            if (error.Contains("does not have any commits yet", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOutput.Ok(new { action = "log", commits = Array.Empty<object>(), count = 0, limit }, ["The repository has no commits yet."]);
            }

            var code = error.Contains("unknown revision", StringComparison.OrdinalIgnoreCase) ||
                       error.Contains("bad revision", StringComparison.OrdinalIgnoreCase) ||
                       error.Contains("ambiguous argument", StringComparison.OrdinalIgnoreCase)
                ? "invalid_revision"
                : "log_failed";
            return CapabilityResult.Fail(error, code);
        }

        var commits = new List<object>();
        foreach (var raw in outcome.StandardOutput.Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            var record = raw.TrimStart('\n', '\r');
            if (record.Length == 0)
            {
                continue;
            }

            var fields = record.Split('\x1f');
            if (fields.Length < 9)
            {
                continue;
            }

            commits.Add(new
            {
                hash = fields[0],
                shortHash = fields[1],
                authorName = fields[2],
                authorEmail = fields[3],
                authorDate = fields[4],
                parents = SplitList(fields[5], ' '),
                refs = SplitList(fields[6], ','),
                subject = fields[7],
                body = fields[8].Trim()
            });
        }

        return JsonOutput.Ok(new
        {
            action = "log",
            count = commits.Count,
            limit,
            @ref = string.IsNullOrWhiteSpace(refName) ? "HEAD" : refName,
            path = resolvedPath,
            commits
        });
    }

    private async Task<CapabilityResult> ShowAsync(
        GitRepository repo,
        string? commit,
        bool includePatch,
        int maxPatchChars,
        CancellationToken cancellationToken)
    {
        var commitError = GitRefValidator.ValidateRevision(commit, "commit");
        if (commitError is not null)
        {
            return CapabilityResult.Fail(commitError, "invalid_arguments");
        }

        var metadataOutcome = await _git.RunAsync(
            repo.Root,
            ["log", "-1", "--date=iso-strict", "--format=%H%x1f%h%x1f%an%x1f%ae%x1f%aI%x1f%cn%x1f%ce%x1f%cI%x1f%P%x1f%D%x1f%s%x1f%b", commit!, "--"],
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!metadataOutcome.Succeeded)
        {
            var error = GitRunner.DescribeFailure(metadataOutcome);
            var code = error.Contains("unknown revision", StringComparison.OrdinalIgnoreCase) ||
                       error.Contains("bad revision", StringComparison.OrdinalIgnoreCase) ||
                       error.Contains("ambiguous argument", StringComparison.OrdinalIgnoreCase)
                ? "invalid_revision"
                : "commit_show_failed";
            return CapabilityResult.Fail(error, code);
        }

        var fields = metadataOutcome.StandardOutput.TrimEnd('\n', '\r').Split('\x1f');
        if (fields.Length < 12)
        {
            return CapabilityResult.Fail("Git returned unexpected commit metadata.", "commit_show_failed");
        }

        var diffResult = await GitDiffService.InspectAsync(
            _git,
            repo,
            new DiffQuery("commit", null, commit, null, null, [], 3, includePatch, maxPatchChars),
            cancellationToken).ConfigureAwait(false);
        if (diffResult.Diff is null)
        {
            return DiffArgumentSupport.ToFailure(diffResult);
        }

        var diff = diffResult.Diff;
        return JsonOutput.Ok(new
        {
            action = "show",
            commit = new
            {
                hash = fields[0],
                shortHash = fields[1],
                authorName = fields[2],
                authorEmail = fields[3],
                authorDate = fields[4],
                committerName = fields[5],
                committerEmail = fields[6],
                commitDate = fields[7],
                parents = SplitList(fields[8], ' '),
                refs = SplitList(fields[9], ','),
                subject = fields[10],
                body = fields[11].Trim()
            },
            files = diff.Files.Select(file => new
            {
                path = file.Path,
                status = file.Status,
                originalPath = file.OriginalPath,
                additions = file.Additions,
                deletions = file.Deletions,
                binary = file.Binary
            }),
            summary = new
            {
                filesChanged = diff.Files.Count,
                additions = diff.Additions,
                deletions = diff.Deletions,
                binaryFiles = diff.BinaryFiles
            },
            patch = diff.Patch,
            patchTruncated = diff.PatchTruncated,
            warnings = diff.Warnings
        }, diff.Warnings);
    }

    private static IReadOnlyList<string> SplitList(string value, char separator) =>
        value.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
