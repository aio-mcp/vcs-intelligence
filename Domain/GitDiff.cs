using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Domain;

internal sealed record GitChangedFile(
    string Path,
    string Status,
    string? OriginalPath,
    int? Additions,
    int? Deletions,
    bool Binary);

internal sealed record GitDiffResult(
    string Scope,
    string? BaseRef,
    string? CommitRef,
    string? FromRef,
    string? ToRef,
    IReadOnlyList<GitChangedFile> Files,
    int Additions,
    int Deletions,
    int BinaryFiles,
    string Patch,
    bool PatchTruncated,
    IReadOnlyList<string> Warnings)
{
    public bool HasChanges => Files.Count > 0;

    public object ToJson() => new
    {
        scope = Scope,
        @base = BaseRef,
        commit = CommitRef,
        from = FromRef,
        to = ToRef,
        hasChanges = HasChanges,
        files = Files.Select(file => new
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
            filesChanged = Files.Count,
            additions = Additions,
            deletions = Deletions,
            binaryFiles = BinaryFiles
        },
        patch = Patch,
        patchTruncated = PatchTruncated,
        warnings = Warnings
    };
}

internal sealed record DiffCollectionResult(GitDiffResult? Diff, string? Error, string? ErrorCode, object? Details = null);

internal sealed record DiffQuery(
    string Scope,
    string? BaseRef,
    string? CommitRef,
    string? FromRef,
    string? ToRef,
    IReadOnlyList<string> Paths,
    int ContextLines,
    bool IncludePatch,
    int MaxPatchChars);

/// <summary>Collects structured diff metadata and patch text across working-tree, index and commit scopes.</summary>
internal static class GitDiffService
{
    public static async Task<DiffCollectionResult> InspectAsync(
        GitRunner git,
        GitRepository repository,
        DiffQuery query,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var scope = query.Scope;

        var headCheck = await git.RunAsync(repository.Root, ["rev-parse", "--verify", "--quiet", "HEAD^{commit}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!headCheck.Started)
        {
            return new DiffCollectionResult(null, GitRunner.DescribeFailure(headCheck), "git_unavailable");
        }

        var hasHead = headCheck.Succeeded;
        var pathArgs = query.Paths.Count > 0 ? new List<string> { "--" }.Concat(query.Paths).ToList() : new List<string>();

        List<string> nameStatusArgs;
        List<string> numstatArgs;
        List<string> patchArgs;
        string? baseRef = null;
        string? commitRef = null;
        string? fromRef = null;
        string? toRef = null;

        switch (scope)
        {
            case "working":
                if (hasHead)
                {
                    nameStatusArgs = ["diff", "--name-status", "-z", "-M", "HEAD"];
                    numstatArgs = ["diff", "--numstat", "-z", "-M", "HEAD"];
                    patchArgs = BuildPatchArgs(query.ContextLines, "HEAD");
                }
                else
                {
                    nameStatusArgs = ["diff", "--cached", "--name-status", "-z", "-M"];
                    numstatArgs = ["diff", "--cached", "--numstat", "-z", "-M"];
                    patchArgs = BuildPatchArgs(query.ContextLines, "--cached");
                    warnings.Add("The repository has no commits yet; the 'working' scope shows staged changes against the empty tree only.");
                }

                break;

            case "staged":
                nameStatusArgs = ["diff", "--cached", "--name-status", "-z", "-M"];
                numstatArgs = ["diff", "--cached", "--numstat", "-z", "-M"];
                patchArgs = BuildPatchArgs(query.ContextLines, "--cached");
                break;

            case "unstaged":
                nameStatusArgs = ["diff", "--name-status", "-z", "-M"];
                numstatArgs = ["diff", "--numstat", "-z", "-M"];
                patchArgs = BuildPatchArgs(query.ContextLines);
                break;

            case "branch":
            {
                baseRef = query.BaseRef?.Trim();
                var error = GitRefValidator.ValidateRevision(baseRef, "base");
                if (error is not null)
                {
                    return new DiffCollectionResult(null, error, "invalid_arguments");
                }

                if (!hasHead)
                {
                    return new DiffCollectionResult(null, "The repository has no commits yet, so branch comparison is not available.", "no_head");
                }

                var range = $"{baseRef}...HEAD";
                nameStatusArgs = ["diff", "--name-status", "-z", "-M", range];
                numstatArgs = ["diff", "--numstat", "-z", "-M", range];
                patchArgs = BuildPatchArgs(query.ContextLines, range);
                break;
            }

            case "commit":
            {
                commitRef = query.CommitRef?.Trim();
                var error = GitRefValidator.ValidateRevision(commitRef, "commit");
                if (error is not null)
                {
                    return new DiffCollectionResult(null, error, "invalid_arguments");
                }

                var resolved = await git.RunAsync(repository.Root, ["rev-parse", "--verify", "--quiet", $"{commitRef}^{{commit}}"], cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!resolved.Started)
                {
                    return new DiffCollectionResult(null, GitRunner.DescribeFailure(resolved), "git_unavailable");
                }

                if (!resolved.Succeeded)
                {
                    return new DiffCollectionResult(null, $"Revision '{commitRef}' does not resolve to a commit.", "invalid_revision");
                }

                var parent = await git.RunAsync(repository.Root, ["rev-parse", "--verify", "--quiet", $"{commitRef}^"], cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!parent.Started)
                {
                    return new DiffCollectionResult(null, GitRunner.DescribeFailure(parent), "git_unavailable");
                }

                if (parent.Succeeded)
                {
                    var parentCommit = GitRunner.Lines(parent.StandardOutput).FirstOrDefault() ?? $"{commitRef}^";
                    nameStatusArgs = ["diff", "--name-status", "-z", "-M", parentCommit, commitRef!];
                    numstatArgs = ["diff", "--numstat", "-z", "-M", parentCommit, commitRef!];
                    patchArgs = BuildPatchArgs(query.ContextLines, parentCommit, commitRef!);
                }
                else
                {
                    nameStatusArgs = ["diff-tree", "--no-commit-id", "-r", "--root", "-M", "--name-status", "-z", commitRef!];
                    numstatArgs = ["diff-tree", "--no-commit-id", "-r", "--root", "-M", "--numstat", "-z", commitRef!];
                    patchArgs = ["show", "--format=", "--no-color", "--no-ext-diff", "--root", "-M", $"-U{query.ContextLines}", commitRef!];
                }

                break;
            }

            case "range":
            {
                fromRef = query.FromRef?.Trim();
                toRef = query.ToRef?.Trim();
                var fromError = GitRefValidator.ValidateRevision(fromRef, "from");
                if (fromError is not null)
                {
                    return new DiffCollectionResult(null, fromError, "invalid_arguments");
                }

                var toError = GitRefValidator.ValidateRevision(toRef, "to");
                if (toError is not null)
                {
                    return new DiffCollectionResult(null, toError, "invalid_arguments");
                }

                nameStatusArgs = ["diff", "--name-status", "-z", "-M", fromRef!, toRef!];
                numstatArgs = ["diff", "--numstat", "-z", "-M", fromRef!, toRef!];
                patchArgs = BuildPatchArgs(query.ContextLines, fromRef!, toRef!);
                break;
            }

            default:
                return new DiffCollectionResult(null, $"Unsupported diff scope '{scope}'.", "invalid_arguments");
        }

        nameStatusArgs.AddRange(pathArgs);
        numstatArgs.AddRange(pathArgs);
        if (scope != "commit")
        {
            patchArgs.AddRange(pathArgs);
        }
        else
        {
            patchArgs.AddRange(pathArgs);
        }

        var nameStatus = await git.RunAsync(repository.Root, nameStatusArgs, timeoutMs: GitRunner.DefaultTimeoutMs, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!nameStatus.Succeeded)
        {
            var code = LooksLikeRevisionError(nameStatus) ? "invalid_revision" : "diff_failed";
            return new DiffCollectionResult(null, GitRunner.DescribeFailure(nameStatus), code);
        }

        var numstat = await git.RunAsync(repository.Root, numstatArgs, timeoutMs: GitRunner.DefaultTimeoutMs, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!numstat.Succeeded)
        {
            var code = LooksLikeRevisionError(numstat) ? "invalid_revision" : "diff_failed";
            return new DiffCollectionResult(null, GitRunner.DescribeFailure(numstat), code);
        }

        var patch = string.Empty;
        var patchTruncated = false;
        if (query.IncludePatch)
        {
            var patchOutcome = await git.RunAsync(repository.Root, patchArgs, timeoutMs: GitRunner.DefaultTimeoutMs, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!patchOutcome.Succeeded)
            {
                var code = LooksLikeRevisionError(patchOutcome) ? "invalid_revision" : "diff_failed";
                return new DiffCollectionResult(null, GitRunner.DescribeFailure(patchOutcome), code);
            }

            patch = patchOutcome.StandardOutput;
            if (patch.Length > query.MaxPatchChars)
            {
                patch = patch[..query.MaxPatchChars] + "\n… [patch truncated]";
                patchTruncated = true;
                warnings.Add($"Patch output exceeded {query.MaxPatchChars} characters and was truncated.");
            }
        }

        var nameEntries = ParseNameStatus(nameStatus.StandardOutput);
        var numstats = ParseNumstat(numstat.StandardOutput);
        var files = new List<GitChangedFile>(nameEntries.Count);
        foreach (var entry in nameEntries)
        {
            var key = entry.Path;
            numstats.TryGetValue(key, out var stat);
            if (stat is null && entry.OriginalPath is not null)
            {
                numstats.TryGetValue(entry.OriginalPath, out stat);
            }

            files.Add(new GitChangedFile(
                key,
                entry.Status,
                entry.OriginalPath,
                stat?.Additions,
                stat?.Deletions,
                stat?.Binary ?? false));
        }

        var additions = files.Sum(file => file.Additions ?? 0);
        var deletions = files.Sum(file => file.Deletions ?? 0);
        var binaryFiles = files.Count(file => file.Binary);

        var result = new GitDiffResult(
            scope,
            baseRef,
            commitRef,
            fromRef,
            toRef,
            files,
            additions,
            deletions,
            binaryFiles,
            patch,
            patchTruncated,
            warnings);

        return new DiffCollectionResult(result, null, null);
    }

    private static List<string> BuildPatchArgs(int contextLines, params string[] extra)
    {
        var args = new List<string> { "diff", "--no-color", "--no-ext-diff", $"-U{contextLines}", "-M" };
        args.AddRange(extra);
        return args;
    }

    private static bool LooksLikeRevisionError(ProcessOutcome outcome)
    {
        var text = outcome.StandardError + "\n" + outcome.StandardOutput;
        return text.Contains("unknown revision", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("bad revision", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("ambiguous argument", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("not a valid object name", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record NameStatusEntry(string Path, string Status, string? OriginalPath);

    private static List<NameStatusEntry> ParseNameStatus(string output)
    {
        var tokens = GitRunner.SplitNul(output);
        var entries = new List<NameStatusEntry>();
        for (var index = 0; index < tokens.Count; index++)
        {
            var code = tokens[index];
            if (code.Length == 0)
            {
                continue;
            }

            var status = MapStatus(code);
            if (code[0] is 'R' or 'C')
            {
                if (index + 2 >= tokens.Count)
                {
                    break;
                }

                var original = tokens[++index];
                var path = tokens[++index];
                entries.Add(new NameStatusEntry(path, status, original));
            }
            else
            {
                if (index + 1 >= tokens.Count)
                {
                    break;
                }

                entries.Add(new NameStatusEntry(tokens[++index], status, null));
            }
        }

        return entries;
    }

    private sealed record NumstatEntry(int? Additions, int? Deletions, bool Binary);

    private static Dictionary<string, NumstatEntry> ParseNumstat(string output)
    {
        var map = new Dictionary<string, NumstatEntry>(StringComparer.Ordinal);
        var tokens = GitRunner.SplitNul(output);
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Length == 0)
            {
                continue;
            }

            var parts = token.Split('\t');
            if (parts.Length < 3)
            {
                continue;
            }

            var additions = ParseCount(parts[0]);
            var deletions = ParseCount(parts[1]);
            var binary = parts[0] == "-" && parts[1] == "-";
            var path = parts[2];
            if (path.Length == 0)
            {
                // Rename/copy entries are followed by the pre-image and post-image paths as separate NUL fields.
                if (index + 2 >= tokens.Count)
                {
                    break;
                }

                index++;
                path = tokens[++index];
            }

            map[path] = new NumstatEntry(additions, deletions, binary);
        }

        return map;
    }

    private static int? ParseCount(string value) => int.TryParse(value, out var count) ? count : null;

    private static string MapStatus(string code) => code.Length == 0 ? "unknown" : code[0] switch
    {
        'A' => "added",
        'M' => "modified",
        'D' => "deleted",
        'R' => "renamed",
        'C' => "copied",
        'T' => "type_changed",
        'U' => "unmerged",
        'B' => "broken",
        _ => code
    };
}
