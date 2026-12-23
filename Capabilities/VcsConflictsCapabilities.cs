using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Inspects unresolved merge/rebase conflicts without modifying files: lists conflicted paths,
/// the stage 1/2/3 index entries (base, ours, theirs) and conflict-marker counts in the working file.
/// </summary>
public sealed class VcsConflictInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.conflicts.inspect";

    private const long MaxMarkerScanBytes = 512 * 1024;

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsConflictInspectCapability() : this(new GitRunner())
    {
    }

    internal VcsConflictInspectCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the conflict inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect Git Conflicts",
        Description =
            "Reports unresolved conflict paths with index stages (base, ours, theirs) and working-file conflict marker counts, " +
            "plus the in-progress operation and resolution next steps. Read-only.",
        Tags = ["vcs", "git", "conflict", "merge", "rebase", "inspect", "read"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["conflicts"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.ProcessExecution],
        Skills = ["vcs-conflict-resolution", "vcs-procedure-resolve-conflicts"],
        Requires = [VcsStatusCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {},
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Inspects unresolved conflicts and in-progress operation state.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (repository, failure) = await GitRepositoryResolver.ResolveAsync(invocation.Services, _git, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var repo = repository!;
        var statusRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (statusRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {statusRead.Error}", "git_status_failed");
        }

        var status = statusRead.Snapshot;
        var conflicts = new List<object>();
        foreach (var conflict in status.Conflicted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stages = await ReadStagesAsync(repo, conflict.Path, cancellationToken).ConfigureAwait(false);
            var markers = ReadMarkers(repo, conflict.Path);
            conflicts.Add(new
            {
                path = conflict.Path,
                status = conflict.Status,
                stages,
                markers
            });
        }

        var nextSteps = status.Conflicted.Count == 0
            ? status.OperationsInProgress.Count > 0
                ? new[]
                {
                    "No unmerged paths remain. Continue the in-progress operation with vcs.integrate action=continue, or abort with action=abort and confirm=true."
                }
                : new[] { "No conflicts are in progress." }
            : new[]
            {
                "Open each conflicted file and understand both sides before editing; use vcs.changes.review or CodeIntelligence symbol context if useful.",
                "Resolve conflicts preserving intended behaviour, remove all <<<<<<< ======= >>>>>>> markers, and build or test the affected code.",
                "Mark resolved files with vcs.conflicts.resolve action=stage and paths=[...].",
                "Continue with vcs.integrate action=continue, or abort with vcs.integrate action=abort and confirm=true."
            };

        return JsonOutput.Ok(new
        {
            repository = new { root = repo.Root },
            inProgress = status.Conflicted.Count > 0 || status.OperationsInProgress.Count > 0,
            operationsInProgress = status.OperationsInProgress,
            conflicts,
            conflictCount = status.Conflicted.Count,
            nextSteps
        });
    }

    private async Task<IReadOnlyList<object>> ReadStagesAsync(GitRepository repo, string path, CancellationToken cancellationToken)
    {
        var outcome = await _git.RunAsync(repo.Root, ["ls-files", "-u", "-z", "--", path], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return [];
        }

        var stages = new List<object>();
        foreach (var token in GitRunner.SplitNul(outcome.StandardOutput))
        {
            var tab = token.IndexOf('\t');
            if (tab <= 0)
            {
                continue;
            }

            var parts = token[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || !int.TryParse(parts[2], out var stage))
            {
                continue;
            }

            stages.Add(new
            {
                stage,
                name = stage switch { 1 => "base", 2 => "ours", 3 => "theirs", _ => "unknown" },
                hash = parts[1]
            });
        }

        return stages;
    }

    private static object ReadMarkers(GitRepository repo, string path)
    {
        var fullPath = RepoPath.Combine(repo.Root, path);
        try
        {
            if (!File.Exists(fullPath))
            {
                return new { fileExists = false, start = 0, separator = 0, end = 0 };
            }

            var fileInfo = new FileInfo(fullPath);
            if (fileInfo.Length > MaxMarkerScanBytes)
            {
                return new { fileExists = true, tooLargeToScan = true, start = (int?)null, separator = (int?)null, end = (int?)null };
            }

            var start = 0;
            var separator = 0;
            var end = 0;
            foreach (var line in File.ReadLines(fullPath))
            {
                if (line.StartsWith("<<<<<<<", StringComparison.Ordinal))
                {
                    start++;
                }
                else if (line.StartsWith("=======", StringComparison.Ordinal))
                {
                    separator++;
                }
                else if (line.StartsWith(">>>>>>>", StringComparison.Ordinal))
                {
                    end++;
                }
            }

            return new { fileExists = true, tooLargeToScan = false, start, separator, end };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new { fileExists = false, error = ex.Message, start = 0, separator = 0, end = 0 };
        }
    }
}

/// <summary>
/// Marks conflicted paths as resolved (git add) or selects one side of a conflict (--ours/--theirs,
/// requiring confirm=true because the other side is discarded from the working file).
/// </summary>
public sealed class VcsConflictResolveCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.conflicts.resolve";

    private static readonly string[] Actions = ["stage", "take_ours", "take_theirs"];

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsConflictResolveCapability() : this(new GitRunner())
    {
    }

    internal VcsConflictResolveCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the conflict resolution assistance capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Resolve Git Conflicts",
        Description =
            "Marks explicitly listed conflicted files as resolved (git add) after the user or model has edited them, or takes the " +
            "'ours' or 'theirs' side of selected conflicts (requires confirm=true because the other side is discarded from the working file). " +
            "Returns remaining conflicts and verification.",
        Tags = ["vcs", "git", "conflict", "resolve", "stage", "ours", "theirs", "write"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["conflict-resolution"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.ProcessExecution],
        Skills = ["vcs-conflict-resolution", "vcs-procedure-resolve-conflicts"],
        Requires = [VcsConflictInspectCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action", "paths"],
              "properties": {
                "action": {
                  "type": "string",
                  "enum": ["stage", "take_ours", "take_theirs"],
                  "description": "stage marks edited files resolved with git add; take_ours/take_theirs replace each file with one side of the conflict and stage it."
                },
                "paths": {
                  "oneOf": [
                    { "type": "string" },
                    { "type": "array", "items": { "type": "string" } }
                  ],
                  "description": "Repository-relative paths of currently conflicted files."
                },
                "confirm": {
                  "type": "boolean",
                  "description": "Explicit user approval required for take_ours/take_theirs because the discarded side is removed from the working file. Defaults to false."
                }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Marks conflicts resolved or takes one side.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        IReadOnlyList<string> rawPaths;
        bool confirm;
        try
        {
            var rawAction = CapabilityArguments.GetRequiredString(invocation.Arguments, "action");
            action = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            rawPaths = CapabilityArguments.GetOptionalStringList(invocation.Arguments, "paths");
            confirm = CapabilityArguments.GetOptionalBool(invocation.Arguments, "confirm", false);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (rawPaths.Count == 0)
        {
            return CapabilityResult.Fail("Argument 'paths' is required and must list at least one conflicted file.", "invalid_arguments");
        }

        if (action is "take_ours" or "take_theirs" && !confirm)
        {
            return CapabilityResult.Fail(
                "Taking one side discards the other side from the working file. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var (repository, failure) = await GitRepositoryResolver.ResolveAsync(invocation.Services, _git, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var repo = repository!;
        IReadOnlyList<string> paths;
        try
        {
            paths = RepoPath.ResolveRepositoryPaths(repo.Root, rawPaths, "paths");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var beforeRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (beforeRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {beforeRead.Error}", "git_status_failed");
        }

        var before = beforeRead.Snapshot;
        if (before.Conflicted.Count == 0)
        {
            return CapabilityResult.Fail("There are no unresolved conflicts to resolve.", "no_conflicts");
        }

        var conflictedPaths = before.Conflicted.Select(item => item.Path).ToHashSet(StringComparer.Ordinal);
        var notConflicted = paths.Where(path => !conflictedPaths.Contains(path)).ToList();
        if (notConflicted.Count > 0)
        {
            return JsonOutput.Failed(
                $"These paths are not currently conflicted: {string.Join(", ", notConflicted)}.",
                "not_conflicted",
                new { notConflicted, conflicts = before.Conflicted });
        }

        if (action is "take_ours" or "take_theirs")
        {
            var side = action == "take_ours" ? "--ours" : "--theirs";
            var checkoutOutcome = await _git.RunAsync(repo.Root, ["checkout", side, "--", .. paths], cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!checkoutOutcome.Succeeded)
            {
                return GitErrors.CommandFailed(checkoutOutcome, "take_side_failed", new { action, paths });
            }
        }

        var addOutcome = await _git.RunAsync(repo.Root, ["add", "--", .. paths], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!addOutcome.Succeeded)
        {
            return GitErrors.CommandFailed(addOutcome, "stage_resolution_failed", new { action, paths });
        }

        var afterRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var after = afterRead.Snapshot;
        var remaining = after?.Conflicted ?? [];
        var remainingPaths = remaining.Select(item => item.Path).ToList();
        var resolvedPaths = paths.Where(path => !remainingPaths.Contains(path, StringComparer.Ordinal)).ToList();
        return JsonOutput.Ok(new
        {
            action,
            resolvedPaths,
            remainingConflicts = remaining,
            remainingCount = remaining.Count,
            operationsInProgress = after?.OperationsInProgress ?? [],
            status = after is null ? null : GitStatusJson.Project(after),
            verification = new
            {
                allRequestedResolved = resolvedPaths.Count == paths.Count,
                remainingCount = remaining.Count,
                nextStep = remaining.Count == 0
                    ? "All conflicts are marked resolved. Continue the operation with vcs.integrate action=continue."
                    : "Resolve the remaining conflicted files before continuing."
            }
        });
    }
}
