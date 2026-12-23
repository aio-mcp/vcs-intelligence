using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Synchronises with remote repositories: fetch (with pruning), pull (fast-forward by default,
/// optional rebase or merge) and push (never forced unless force-with-lease is explicitly confirmed).
/// Returns structured conflict state when a pull stops on conflicts and verifies tracking state after each operation.
/// </summary>
public sealed class VcsSyncCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.sync";

    private static readonly string[] Actions = ["fetch", "pull", "push"];
    private static readonly string[] Strategies = ["ff-only", "rebase", "merge"];

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsSyncCapability() : this(new GitRunner())
    {
    }

    internal VcsSyncCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the remote synchronisation capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Synchronise with Git Remote",
        Description =
            "Runs a remote operation: fetch (with prune and structured update summary), pull (fast-forward only by default, " +
            "or rebase/merge when requested; reports conflicts as structured state) or push (safe by default, sets upstream when needed, " +
            "never rewrites history unless force_with_lease=true with confirm=true). Requires network access and an authenticated Git remote.",
        Tags = ["vcs", "git", "remote", "fetch", "pull", "push", "sync", "write", "network"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["sync-result"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-procedure-sync-remote", "vcs-git-fundamentals", "vcs-merge-vs-rebase", "vcs-safety-and-recovery"],
        Requires = [VcsStatusCapability.CapabilityId, VcsRemoteManageCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": {
                  "type": "string",
                  "enum": ["fetch", "pull", "push"],
                  "description": "Remote synchronisation operation."
                },
                "remote": { "type": "string", "description": "Remote name such as origin. Defaults to the branch upstream or the sole configured remote." },
                "branch": { "type": "string", "description": "Branch to pull or push. Defaults to the current branch." },
                "prune": { "type": "boolean", "description": "For fetch: prune deleted remote-tracking refs. Defaults to true." },
                "strategy": {
                  "type": "string",
                  "enum": ["ff-only", "rebase", "merge"],
                  "description": "For pull: integration strategy. ff-only refuses divergent histories; rebase replays local commits; merge creates a merge commit. Defaults to ff-only."
                },
                "set_upstream": { "type": "boolean", "description": "For push: set the upstream branch with -u when needed. Defaults to true." },
                "follow_tags": { "type": "boolean", "description": "For push: push annotated tags reachable from the pushed commit. Defaults to false." },
                "force_with_lease": { "type": "boolean", "description": "For push: use --force-with-lease. Requires confirm=true and explicit user approval. Defaults to false." },
                "confirm": { "type": "boolean", "description": "Explicit user approval for force-with-lease push. Defaults to false." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested remote synchronisation operation.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        string? remote;
        string? branch;
        bool prune;
        string strategy;
        bool setUpstream;
        bool followTags;
        bool forceWithLease;
        bool confirm;
        try
        {
            var rawAction = CapabilityArguments.GetRequiredString(invocation.Arguments, "action");
            action = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            remote = CapabilityArguments.GetOptionalString(invocation.Arguments, "remote")?.Trim();
            branch = CapabilityArguments.GetOptionalString(invocation.Arguments, "branch")?.Trim();
            prune = CapabilityArguments.GetOptionalBool(invocation.Arguments, "prune", true);
            strategy = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "strategy", "ff-only", Strategies);
            setUpstream = CapabilityArguments.GetOptionalBool(invocation.Arguments, "set_upstream", true);
            followTags = CapabilityArguments.GetOptionalBool(invocation.Arguments, "follow_tags", false);
            forceWithLease = CapabilityArguments.GetOptionalBool(invocation.Arguments, "force_with_lease", false);
            confirm = CapabilityArguments.GetOptionalBool(invocation.Arguments, "confirm", false);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (!string.IsNullOrWhiteSpace(remote))
        {
            var remoteError = GitRefValidator.ValidateRemoteName(remote, "remote");
            if (remoteError is not null)
            {
                return CapabilityResult.Fail(remoteError, "invalid_arguments");
            }
        }

        if (!string.IsNullOrWhiteSpace(branch))
        {
            var branchError = GitRefValidator.ValidateBranchOrTagName(branch, "branch");
            if (branchError is not null)
            {
                return CapabilityResult.Fail(branchError, "invalid_arguments");
            }
        }

        var (repository, failure) = await GitRepositoryResolver.ResolveAsync(invocation.Services, _git, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var repo = repository!;
        var (remoteNames, remoteListError) = await ReadRemoteNamesAsync(repo, cancellationToken).ConfigureAwait(false);
        if (remoteListError is not null)
        {
            return CapabilityResult.Fail(remoteListError, "remote_list_failed");
        }

        if (!string.IsNullOrWhiteSpace(remote) && !remoteNames.Contains(remote, StringComparer.Ordinal))
        {
            return JsonOutput.Failed(
                $"Remote '{remote}' is not configured. Configured remotes: {(remoteNames.Count == 0 ? "(none)" : string.Join(", ", remoteNames))}.",
                "remote_not_found",
                new { remotes = remoteNames });
        }

        return action switch
        {
            "fetch" => await FetchAsync(repo, remote, prune, cancellationToken).ConfigureAwait(false),
            "pull" => await PullAsync(repo, remote, branch, strategy, cancellationToken).ConfigureAwait(false),
            "push" => await PushAsync(repo, remote, branch, setUpstream, followTags, forceWithLease, confirm, remoteNames, cancellationToken).ConfigureAwait(false),
            _ => CapabilityResult.Fail($"Unsupported sync action '{action}'.", "invalid_arguments")
        };
    }

    private async Task<CapabilityResult> FetchAsync(GitRepository repo, string? remote, bool prune, CancellationToken cancellationToken)
    {
        var args = new List<string> { "fetch" };
        if (prune)
        {
            args.Add("--prune");
        }

        if (!string.IsNullOrWhiteSpace(remote))
        {
            args.Add(remote);
        }

        var outcome = await _git.RunAsync(repo.Root, args, timeoutMs: GitRunner.NetworkTimeoutMs, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "fetch_failed", new
            {
                action = "fetch",
                remote,
                stderr = GitRunner.Truncate(outcome.StandardError.Trim(), 2000),
                hints = new[]
                {
                    "Verify network access and remote credentials (HTTPS token or SSH key).",
                    "Check that the remote URL is correct with vcs.remote.manage action=list."
                }
            });
        }

        var statusRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var updates = GitRunner.Lines(outcome.StandardError + "\n" + outcome.StandardOutput).Take(30).ToList();
        return JsonOutput.Ok(new
        {
            action = "fetch",
            completed = true,
            remote = string.IsNullOrWhiteSpace(remote) ? "(default)" : remote,
            pruned = prune,
            updates,
            status = statusRead.Snapshot is null ? null : GitStatusJson.Project(statusRead.Snapshot),
            verification = new
            {
                fetched = true,
                ahead = statusRead.Snapshot?.Ahead,
                behind = statusRead.Snapshot?.Behind
            }
        });
    }

    private async Task<CapabilityResult> PullAsync(
        GitRepository repo,
        string? remote,
        string? branch,
        string strategy,
        CancellationToken cancellationToken)
    {
        var beforeRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (beforeRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {beforeRead.Error}", "git_status_failed");
        }

        var before = beforeRead.Snapshot;
        if (before.OperationsInProgress.Count > 0 || before.Conflicted.Count > 0)
        {
            return JsonOutput.Failed(
                $"A Git operation is already in progress ({string.Join(", ", before.OperationsInProgress)}). Finish or abort it before pulling.",
                "operation_in_progress",
                new { operationsInProgress = before.OperationsInProgress, conflicts = before.Conflicted });
        }

        if (before.HasTrackedChanges)
        {
            return JsonOutput.Failed(
                "The working tree has staged or unstaged changes. Commit or stash them before pulling so integration cannot mix unrelated work with incoming changes.",
                "working_tree_dirty",
                new { status = GitStatusJson.Project(before) });
        }

        var targetRemote = remote;
        if (!string.IsNullOrWhiteSpace(branch) && string.IsNullOrWhiteSpace(targetRemote))
        {
            if (!string.IsNullOrWhiteSpace(before.Upstream) && before.Upstream.Contains('/', StringComparison.Ordinal))
            {
                targetRemote = before.Upstream[..before.Upstream.IndexOf('/')];
            }
            else
            {
                return CapabilityResult.Fail("Argument 'remote' is required when 'branch' is provided and no upstream is configured.", "invalid_arguments");
            }
        }

        var args = new List<string> { "pull" };
        switch (strategy)
        {
            case "ff-only":
                args.Add("--ff-only");
                break;
            case "rebase":
                args.Add("--rebase");
                break;
            case "merge":
                args.Add("--no-rebase");
                args.Add("--no-edit");
                break;
        }

        if (!string.IsNullOrWhiteSpace(targetRemote))
        {
            args.Add(targetRemote);
            if (!string.IsNullOrWhiteSpace(branch))
            {
                args.Add(branch);
            }
        }

        var outcome = await _git.RunAsync(repo.Root, args, timeoutMs: GitRunner.NetworkTimeoutMs, cancellationToken: cancellationToken).ConfigureAwait(false);
        var afterRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var after = afterRead.Snapshot;

        if (after is not null && after.Conflicted.Count > 0)
        {
            string[] conflictSteps =
            [
                "Inspect conflicts with vcs.conflicts.inspect.",
                "Resolve each file (edit, or vcs.conflicts.resolve with take_ours/take_theirs only when appropriate), then mark resolved with vcs.conflicts.resolve action=stage.",
                "Continue with vcs.integrate action=continue or finish the merge, or abort with vcs.integrate action=abort and confirm=true.",
                "Re-run vcs.changes.review and the relevant tests after resolving."
            ];
            return JsonOutput.Ok(new
            {
                action = "pull",
                completed = false,
                outcome = "conflicts",
                strategy,
                remote = targetRemote,
                branch,
                conflicts = after.Conflicted,
                operationsInProgress = after.OperationsInProgress,
                status = GitStatusJson.Project(after),
                nextSteps = conflictSteps
            });
        }

        if (!outcome.Succeeded)
        {
            return JsonOutput.Failed(
                $"Git pull failed: {GitRunner.DescribeFailure(outcome)}",
                "pull_failed",
                new
                {
                    action = "pull",
                    strategy,
                    remote = targetRemote,
                    branch,
                    stderr = GitRunner.Truncate(outcome.StandardError.Trim(), 2000),
                    status = after is null ? null : GitStatusJson.Project(after),
                    hints = new[]
                    {
                        "With strategy=ff-only, divergent local and remote commits must be integrated explicitly (vcs.integrate merge or rebase) before pushing.",
                        "Use strategy=rebase or strategy=merge only when that matches the repository's integration policy.",
                        "Verify network access and remote credentials."
                    }
                });
        }

        var newHead = after?.HeadCommit;
        var previousHead = before.HeadCommit;
        return JsonOutput.Ok(new
        {
            action = "pull",
            completed = true,
            outcome = "updated",
            strategy,
            remote = targetRemote ?? "(upstream)",
            branch = branch ?? before.Branch,
            previousHead,
            newHead,
            updated = !string.Equals(previousHead, newHead, StringComparison.Ordinal),
            status = after is null ? null : GitStatusJson.Project(after),
            verification = new
            {
                completed = true,
                conflicts = after?.Conflicted.Count ?? 0,
                operationsInProgress = after?.OperationsInProgress ?? [],
                ahead = after?.Ahead,
                behind = after?.Behind
            }
        });
    }

    private async Task<CapabilityResult> PushAsync(
        GitRepository repo,
        string? remote,
        string? branch,
        bool setUpstream,
        bool followTags,
        bool forceWithLease,
        bool confirm,
        IReadOnlyList<string> remoteNames,
        CancellationToken cancellationToken)
    {
        if (forceWithLease && !confirm)
        {
            return CapabilityResult.Fail(
                "Force pushing rewrites remote history and can discard collaborators' commits. Obtain explicit user approval and call again with force_with_lease=true and confirm=true. History-rewriting pushes always use --force-with-lease, never plain --force.",
                "confirmation_required");
        }

        var beforeRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (beforeRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {beforeRead.Error}", "git_status_failed");
        }

        var before = beforeRead.Snapshot;
        if (before.OperationsInProgress.Count > 0 || before.Conflicted.Count > 0)
        {
            return JsonOutput.Failed(
                $"A Git operation is in progress ({string.Join(", ", before.OperationsInProgress)}). Finish or abort it before pushing.",
                "operation_in_progress",
                new { operationsInProgress = before.OperationsInProgress, conflicts = before.Conflicted });
        }

        var targetBranch = branch ?? before.Branch;
        if (string.IsNullOrWhiteSpace(targetBranch))
        {
            return CapabilityResult.Fail("HEAD is detached; specify the branch to push or switch to a branch first.", "detached_head");
        }

        var branchError = GitRefValidator.ValidateBranchOrTagName(targetBranch, "branch");
        if (branchError is not null)
        {
            return CapabilityResult.Fail(branchError, "invalid_arguments");
        }

        var explicitTarget = !string.IsNullOrWhiteSpace(remote) || !string.IsNullOrWhiteSpace(branch);
        var flags = new List<string>();
        var targetArgs = new List<string>();
        var targetRemote = remote;

        if (!explicitTarget && !string.IsNullOrWhiteSpace(before.Upstream))
        {
            targetRemote = before.Upstream.Contains('/', StringComparison.Ordinal)
                ? before.Upstream[..before.Upstream.IndexOf('/')]
                : before.Upstream;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(targetRemote))
            {
                if (!string.IsNullOrWhiteSpace(before.Upstream) && before.Upstream.Contains('/', StringComparison.Ordinal))
                {
                    targetRemote = before.Upstream[..before.Upstream.IndexOf('/')];
                }
                else if (remoteNames.Contains("origin", StringComparer.Ordinal))
                {
                    targetRemote = "origin";
                }
                else if (remoteNames.Count == 1)
                {
                    targetRemote = remoteNames[0];
                }
            }

            if (string.IsNullOrWhiteSpace(targetRemote))
            {
                return JsonOutput.Failed(
                    "No remote could be selected. Configure a remote with vcs.remote.manage or pass remote explicitly.",
                    "no_remote_configured",
                    new { remotes = remoteNames });
            }

            if (!remoteNames.Contains(targetRemote, StringComparer.Ordinal))
            {
                return JsonOutput.Failed($"Remote '{targetRemote}' is not configured.", "remote_not_found", new { remotes = remoteNames });
            }

            var needsUpstream = setUpstream && (before.Upstream is null || explicitTarget);
            if (needsUpstream)
            {
                flags.Add("--set-upstream");
            }

            targetArgs.Add(targetRemote);
            targetArgs.Add(targetBranch);
        }

        if (forceWithLease)
        {
            flags.Add("--force-with-lease");
        }

        if (followTags)
        {
            flags.Add("--follow-tags");
        }

        var args = new List<string> { "push" };
        args.AddRange(flags);
        args.AddRange(targetArgs);

        var outcome = await _git.RunAsync(repo.Root, args, timeoutMs: GitRunner.NetworkTimeoutMs, cancellationToken: cancellationToken).ConfigureAwait(false);
        var afterRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var after = afterRead.Snapshot;

        if (!outcome.Succeeded)
        {
            var combinedError = (outcome.StandardError + "\n" + outcome.StandardOutput).ToLowerInvariant();
            var hints = new List<string>();
            if (combinedError.Contains("non-fast-forward", StringComparison.Ordinal) ||
                combinedError.Contains("fetch first", StringComparison.Ordinal) ||
                combinedError.Contains("rejected", StringComparison.Ordinal))
            {
                hints.Add("The remote has commits that are not local. Run vcs.sync action=fetch, integrate with vcs.integrate (merge or rebase), then push again.");
                hints.Add("Do not force push unless the user explicitly approves rewriting remote history.");
            }

            if (combinedError.Contains("permission denied", StringComparison.Ordinal) ||
                combinedError.Contains("authentication failed", StringComparison.Ordinal) ||
                combinedError.Contains("could not read username", StringComparison.Ordinal))
            {
                hints.Add("Authenticate with the remote (HTTPS token or SSH key) and retry.");
            }

            return JsonOutput.Failed(
                $"Git push failed: {GitRunner.DescribeFailure(outcome)}",
                "push_failed",
                new
                {
                    action = "push",
                    remote = targetRemote,
                    branch = targetBranch,
                    forceWithLease,
                    stderr = GitRunner.Truncate(outcome.StandardError.Trim(), 2000),
                    status = after is null ? null : GitStatusJson.Project(after),
                    hints
                });
        }

        return JsonOutput.Ok(new
        {
            action = "push",
            pushed = true,
            remote = targetRemote,
            branch = targetBranch,
            forceWithLease,
            followTags,
            setUpstream = flags.Contains("--set-upstream"),
            status = after is null ? null : GitStatusJson.Project(after),
            verification = new
            {
                pushed = true,
                ahead = after?.Ahead,
                behind = after?.Behind,
                upstream = after?.Upstream,
                remoteContainsHead = after is not null && after.Ahead == 0
            }
        });
    }

    private async Task<(IReadOnlyList<string> Names, string? Error)> ReadRemoteNamesAsync(GitRepository repo, CancellationToken cancellationToken)
    {
        var outcome = await _git.RunAsync(repo.Root, ["remote"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Started)
        {
            return ([], $"Git is not available: {outcome.StartError}. Install Git and ensure it is on PATH.");
        }

        if (!outcome.Succeeded)
        {
            return ([], GitRunner.DescribeFailure(outcome));
        }

        return (GitRunner.Lines(outcome.StandardOutput), null);
    }
}
