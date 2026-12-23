using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Domain;

/// <summary>A changed path in the index or working tree.</summary>
internal sealed record GitStatusItem(string Path, string Status, string? OriginalPath = null);

/// <summary>Parsed representation of <c>git status --porcelain=v2 --branch -z</c>.</summary>
internal sealed record GitStatusSnapshot(
    string? Branch,
    string? HeadCommit,
    bool Detached,
    string? Upstream,
    int? Ahead,
    int? Behind,
    IReadOnlyList<GitStatusItem> Staged,
    IReadOnlyList<GitStatusItem> Unstaged,
    IReadOnlyList<string> Untracked,
    IReadOnlyList<GitStatusItem> Conflicted,
    IReadOnlyList<string> OperationsInProgress)
{
    public bool Clean => Staged.Count == 0 && Unstaged.Count == 0 && Untracked.Count == 0 && Conflicted.Count == 0;

    public bool HasTrackedChanges => Staged.Count > 0 || Unstaged.Count > 0 || Conflicted.Count > 0;
}

/// <summary>Detects in-progress merge, rebase, cherry-pick, revert and bisect state from Git metadata files.</summary>
internal static class GitOperationDetector
{
    public static IReadOnlyList<string> Detect(string gitDir)
    {
        var operations = new List<string>();
        try
        {
            if (File.Exists(Path.Combine(gitDir, "MERGE_HEAD")))
            {
                operations.Add("merge");
            }

            if (Directory.Exists(Path.Combine(gitDir, "rebase-merge")) ||
                Directory.Exists(Path.Combine(gitDir, "rebase-apply")))
            {
                operations.Add("rebase");
            }

            if (File.Exists(Path.Combine(gitDir, "CHERRY_PICK_HEAD")))
            {
                operations.Add("cherry-pick");
            }

            if (File.Exists(Path.Combine(gitDir, "REVERT_HEAD")))
            {
                operations.Add("revert");
            }

            if (File.Exists(Path.Combine(gitDir, "BISECT_LOG")))
            {
                operations.Add("bisect");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Operation detection is supplementary; status still reports conflicts and branch state.
        }

        return operations;
    }
}

/// <summary>Parses porcelain v2 status output into staged, unstaged, untracked and conflicted collections.</summary>
internal static class GitStatusParser
{
    public static GitStatusSnapshot Parse(string output, IReadOnlyList<string> operations)
    {
        string? branch = null;
        string? headCommit = null;
        var detached = false;
        string? upstream = null;
        int? ahead = null;
        int? behind = null;

        var staged = new List<GitStatusItem>();
        var unstaged = new List<GitStatusItem>();
        var untracked = new List<string>();
        var conflicted = new List<GitStatusItem>();

        var tokens = output.Split('\0');
        for (var index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index];
            if (token.Length == 0)
            {
                continue;
            }

            if (token.StartsWith("# ", StringComparison.Ordinal))
            {
                ParseHeader(token, ref branch, ref headCommit, ref detached, ref upstream, ref ahead, ref behind);
                continue;
            }

            switch (token[0])
            {
                case '1':
                {
                    var parts = token.Split(' ', 9);
                    if (parts.Length < 9 || parts[1].Length < 2)
                    {
                        continue;
                    }

                    AddOrdinaryEntry(parts[8], parts[1][0], parts[1][1], null, staged, unstaged);
                    break;
                }

                case '2':
                {
                    var parts = token.Split(' ', 10);
                    if (parts.Length < 10 || parts[1].Length < 2)
                    {
                        continue;
                    }

                    var originalPath = index + 1 < tokens.Length ? tokens[++index] : null;
                    AddOrdinaryEntry(parts[9], parts[1][0], parts[1][1], originalPath, staged, unstaged);
                    break;
                }

                case 'u':
                {
                    var parts = token.Split(' ', 11);
                    if (parts.Length < 11 || parts[1].Length < 2)
                    {
                        continue;
                    }

                    var xy = parts[1];
                    conflicted.Add(new GitStatusItem(parts[10], DescribeConflict(xy[0], xy[1])));
                    break;
                }

                case '?':
                {
                    if (token.Length > 2)
                    {
                        untracked.Add(token[2..]);
                    }

                    break;
                }
            }
        }

        if (headCommit == "(initial)")
        {
            headCommit = null;
        }

        return new GitStatusSnapshot(
            branch,
            headCommit,
            detached,
            upstream,
            ahead,
            behind,
            staged,
            unstaged,
            untracked,
            conflicted,
            operations);
    }

    private static void ParseHeader(
        string line,
        ref string? branch,
        ref string? headCommit,
        ref bool detached,
        ref string? upstream,
        ref int? ahead,
        ref int? behind)
    {
        var body = line[2..];
        if (body.StartsWith("branch.oid ", StringComparison.Ordinal))
        {
            headCommit = body["branch.oid ".Length..].Trim();
        }
        else if (body.StartsWith("branch.head ", StringComparison.Ordinal))
        {
            var value = body["branch.head ".Length..].Trim();
            if (value == "(detached)")
            {
                detached = true;
                branch = null;
            }
            else
            {
                branch = value;
            }
        }
        else if (body.StartsWith("branch.upstream ", StringComparison.Ordinal))
        {
            upstream = body["branch.upstream ".Length..].Trim();
        }
        else if (body.StartsWith("branch.ab ", StringComparison.Ordinal))
        {
            var parts = body["branch.ab ".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                if (part.StartsWith('+') && int.TryParse(part.AsSpan(1), out var aheadCount))
                {
                    ahead = aheadCount;
                }
                else if (part.StartsWith('-') && int.TryParse(part.AsSpan(1), out var behindCount))
                {
                    behind = behindCount;
                }
            }
        }
    }

    private static void AddOrdinaryEntry(
        string path,
        char indexStatus,
        char worktreeStatus,
        string? originalPath,
        List<GitStatusItem> staged,
        List<GitStatusItem> unstaged)
    {
        if (indexStatus != '.')
        {
            staged.Add(new GitStatusItem(path, Describe(indexStatus), originalPath));
        }

        if (worktreeStatus != '.')
        {
            unstaged.Add(new GitStatusItem(path, Describe(worktreeStatus), originalPath));
        }
    }

    private static string Describe(char status) => status switch
    {
        'M' => "modified",
        'T' => "type_changed",
        'A' => "added",
        'D' => "deleted",
        'R' => "renamed",
        'C' => "copied",
        'U' => "unmerged",
        _ => status.ToString()
    };

    private static string DescribeConflict(char x, char y) => (x, y) switch
    {
        ('D', 'D') => "both_deleted",
        ('A', 'U') => "added_by_us",
        ('U', 'D') => "deleted_by_them",
        ('U', 'A') => "added_by_them",
        ('D', 'U') => "deleted_by_us",
        ('A', 'A') => "both_added",
        ('U', 'U') => "both_modified",
        _ => "unmerged"
    };
}

/// <summary>Reads a full status snapshot including in-progress operation state.</summary>
internal static class GitStatusService
{
    public static async Task<(GitStatusSnapshot? Snapshot, string? Error)> ReadAsync(
        GitRunner git,
        GitRepository repository,
        CancellationToken cancellationToken)
    {
        var outcome = await git.RunAsync(
            repository.Root,
            ["status", "--porcelain=v2", "--branch", "--untracked-files=all", "-z"],
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!outcome.Succeeded)
        {
            return (null, GitRunner.DescribeFailure(outcome));
        }

        var operations = GitOperationDetector.Detect(repository.GitDir);
        return (GitStatusParser.Parse(outcome.StandardOutput, operations), null);
    }
}

/// <summary>Builds the canonical JSON projection of a status snapshot.</summary>
internal static class GitStatusJson
{
    public static object Project(GitStatusSnapshot status) => new
    {
        branch = status.Branch,
        detached = status.Detached,
        commit = status.HeadCommit,
        upstream = status.Upstream,
        ahead = status.Ahead,
        behind = status.Behind,
        clean = status.Clean,
        operationsInProgress = status.OperationsInProgress,
        staged = status.Staged.Select(item => new { path = item.Path, status = item.Status, originalPath = item.OriginalPath }),
        unstaged = status.Unstaged.Select(item => new { path = item.Path, status = item.Status, originalPath = item.OriginalPath }),
        untracked = status.Untracked,
        conflicted = status.Conflicted.Select(item => new { path = item.Path, status = item.Status })
    };
}
