using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Integrates branches locally with merge or rebase and manages in-progress operations.
/// Starting an operation requires a clean tracked working tree; conflicts are returned as
/// structured state with next steps instead of raw command output. Abort and skip require confirmation.
/// </summary>
public sealed class VcsIntegrateCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.integrate";

    private static readonly string[] Actions = ["merge", "rebase", "continue", "abort", "skip"];

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsIntegrateCapability() : this(new GitRunner())
    {
    }

    internal VcsIntegrateCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the integration capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Integrate Git Branches (Merge / Rebase)",
        Description =
            "Merges or rebases a ref into the current branch, or continues, skips or aborts an in-progress merge/rebase/cherry-pick/revert. " +
            "Requires a clean tracked working tree to start, reports structured conflict state, and verifies completion or abort.",
        Tags = ["vcs", "git", "merge", "rebase", "integrate", "conflicts", "continue", "abort", "write"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["integration-result"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.ProcessExecution],
        Skills = ["vcs-merge-vs-rebase", "vcs-conflict-resolution", "vcs-procedure-resolve-conflicts", "vcs-procedure-integrate-work"],
        Requires = [VcsStatusCapability.CapabilityId, VcsConflictInspectCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": {
                  "type": "string",
                  "enum": ["merge", "rebase", "continue", "abort", "skip"],
                  "description": "Integration operation. merge/rebase start an operation; continue/abort/skip resume or cancel an in-progress one."
                },
                "ref": { "type": "string", "description": "Branch, tag or commit to merge or rebase onto for action=merge/rebase." },
                "no_ff": { "type": "boolean", "description": "For merge: always create a merge commit even when fast-forward is possible (--no-ff). Defaults to false." },
                "message": { "type": "string", "description": "Optional merge commit message for action=merge." },
                "confirm": { "type": "boolean", "description": "Explicit user approval required for abort and skip, which discard work. Defaults to false." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested integration operation.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        string? reference;
        bool noFf;
        string? message;
        bool confirm;
        try
        {
            var rawAction = CapabilityArguments.GetRequiredString(invocation.Arguments, "action");
            action = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            reference = CapabilityArguments.GetOptionalString(invocation.Arguments, "ref")?.Trim();
            noFf = CapabilityArguments.GetOptionalBool(invocation.Arguments, "no_ff", false);
            message = CapabilityArguments.GetOptionalString(invocation.Arguments, "message");
            confirm = CapabilityArguments.GetOptionalBool(invocation.Arguments, "confirm", false);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (action is "merge" or "rebase")
        {
            var refError = GitRefValidator.ValidateRevision(reference, "ref");
            if (refError is not null)
            {
                return CapabilityResult.Fail(refError, "invalid_arguments");
            }
        }

        var (repository, failure) = await GitRepositoryResolver.ResolveAsync(invocation.Services, _git, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var repo = repository!;
        return action switch
        {
            "merge" => await StartMergeAsync(repo, reference!, noFf, message, cancellationToken).ConfigureAwait(false),
            "rebase" => await StartRebaseAsync(repo, reference!, cancellationToken).ConfigureAwait(false),
            "continue" => await ContinueAsync(repo, cancellationToken).ConfigureAwait(false),
            "abort" => await AbortAsync(repo, confirm, cancellationToken).ConfigureAwait(false),
            "skip" => await SkipAsync(repo, confirm, cancellationToken).ConfigureAwait(false),
            _ => CapabilityResult.Fail($"Unsupported integration action '{action}'.", "invalid_arguments")
        };
    }

    private async Task<CapabilityResult> StartMergeAsync(
        GitRepository repo,
        string reference,
        bool noFf,
        string? message,
        CancellationToken cancellationToken)
    {
        var beforeRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (beforeRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {beforeRead.Error}", "git_status_failed");
        }

        var before = beforeRead.Snapshot;
        var blocker = CheckCanStart(before);
        if (blocker is not null)
        {
            return blocker;
        }

        var args = new List<string> { "merge", "--no-edit" };
        if (noFf)
        {
            args.Add("--no-ff");
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            args.Add("-m");
            args.Add(message);
        }

        args.Add(reference);
        var outcome = await _git.RunAsync(repo.Root, args, cancellationToken: cancellationToken).ConfigureAwait(false);
        var afterRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var after = afterRead.Snapshot;

        if (after is not null && after.Conflicted.Count > 0)
        {
            return ConflictResult("merge", reference, after);
        }

        if (!outcome.Succeeded)
        {
            return JsonOutput.Failed(
                $"Git merge failed: {GitRunner.DescribeFailure(outcome)}",
                "merge_failed",
                new
                {
                    action = "merge",
                    @ref = reference,
                    stderr = GitRunner.Truncate(outcome.StandardError.Trim(), 2000),
                    status = after is null ? null : GitStatusJson.Project(after)
                });
        }

        var alreadyUpToDate = before.HeadCommit == after?.HeadCommit;
        return JsonOutput.Ok(new
        {
            action = "merge",
            completed = true,
            outcome = "merged",
            mergedRef = reference,
            alreadyUpToDate,
            previousHead = before.HeadCommit,
            head = after?.HeadCommit,
            status = after is null ? null : GitStatusJson.Project(after),
            verification = new
            {
                completed = true,
                conflicts = after?.Conflicted.Count ?? 0,
                operationsInProgress = after?.OperationsInProgress ?? [],
                head = after?.HeadCommit
            }
        });
    }

    private async Task<CapabilityResult> StartRebaseAsync(GitRepository repo, string reference, CancellationToken cancellationToken)
    {
        var beforeRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (beforeRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {beforeRead.Error}", "git_status_failed");
        }

        var before = beforeRead.Snapshot;
        var blocker = CheckCanStart(before);
        if (blocker is not null)
        {
            return blocker;
        }

        var outcome = await _git.RunAsync(repo.Root, ["rebase", reference], cancellationToken: cancellationToken).ConfigureAwait(false);
        var afterRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var after = afterRead.Snapshot;

        if (after is not null && after.Conflicted.Count > 0)
        {
            return ConflictResult("rebase", reference, after);
        }

        if (!outcome.Succeeded)
        {
            return JsonOutput.Failed(
                $"Git rebase failed: {GitRunner.DescribeFailure(outcome)}",
                "rebase_failed",
                new
                {
                    action = "rebase",
                    @ref = reference,
                    stderr = GitRunner.Truncate(outcome.StandardError.Trim(), 2000),
                    status = after is null ? null : GitStatusJson.Project(after)
                });
        }

        return JsonOutput.Ok(new
        {
            action = "rebase",
            completed = true,
            outcome = "rebased",
            onto = reference,
            alreadyUpToDate = before.HeadCommit == after?.HeadCommit,
            previousHead = before.HeadCommit,
            head = after?.HeadCommit,
            status = after is null ? null : GitStatusJson.Project(after),
            verification = new
            {
                completed = true,
                conflicts = after?.Conflicted.Count ?? 0,
                operationsInProgress = after?.OperationsInProgress ?? [],
                head = after?.HeadCommit
            }
        });
    }

    private async Task<CapabilityResult> ContinueAsync(GitRepository repo, CancellationToken cancellationToken)
    {
        var beforeRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (beforeRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {beforeRead.Error}", "git_status_failed");
        }

        var before = beforeRead.Snapshot;
        if (before.OperationsInProgress.Count == 0)
        {
            return CapabilityResult.Fail("No merge, rebase, cherry-pick or revert is in progress.", "no_operation_in_progress");
        }

        if (before.Conflicted.Count > 0)
        {
            return JsonOutput.Failed(
                "Conflicts are still unmerged. Resolve each file and mark it resolved with vcs.conflicts.resolve action=stage before continuing.",
                "unresolved_conflicts",
                new
                {
                    conflicts = before.Conflicted,
                    operationsInProgress = before.OperationsInProgress,
                    nextSteps = new[]
                    {
                        "Inspect conflicts with vcs.conflicts.inspect.",
                        "Edit the files to resolve conflicts, then run vcs.conflicts.resolve action=stage with the resolved paths.",
                        "Call vcs.integrate action=continue again."
                    }
                });
        }

        var operation = before.OperationsInProgress.FirstOrDefault();
        var args = operation switch
        {
            "rebase" => new[] { "rebase", "--continue" },
            "merge" => new[] { "commit", "--no-edit" },
            "cherry-pick" => new[] { "cherry-pick", "--continue" },
            "revert" => new[] { "revert", "--continue" },
            _ => null
        };
        if (args is null)
        {
            return CapabilityResult.Fail($"Continuing operation '{operation}' is not supported by this capability.", "unsupported_operation");
        }

        var outcome = await _git.RunAsync(repo.Root, args, cancellationToken: cancellationToken).ConfigureAwait(false);
        var afterRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var after = afterRead.Snapshot;

        if (after is not null && after.Conflicted.Count > 0)
        {
            return ConflictResult(operation!, null, after);
        }

        if (!outcome.Succeeded)
        {
            return JsonOutput.Failed(
                $"Could not continue the {operation}: {GitRunner.DescribeFailure(outcome)}",
                "continue_failed",
                new
                {
                    action = "continue",
                    operation,
                    stderr = GitRunner.Truncate(outcome.StandardError.Trim(), 2000),
                    status = after is null ? null : GitStatusJson.Project(after)
                });
        }

        return JsonOutput.Ok(new
        {
            action = "continue",
            completed = true,
            operation,
            previousHead = before.HeadCommit,
            head = after?.HeadCommit,
            status = after is null ? null : GitStatusJson.Project(after),
            verification = new
            {
                completed = true,
                conflicts = after?.Conflicted.Count ?? 0,
                operationsInProgress = after?.OperationsInProgress ?? []
            }
        });
    }

    private async Task<CapabilityResult> AbortAsync(GitRepository repo, bool confirm, CancellationToken cancellationToken)
    {
        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Aborting discards conflict-resolution progress. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var beforeRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (beforeRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {beforeRead.Error}", "git_status_failed");
        }

        var before = beforeRead.Snapshot;
        if (before.OperationsInProgress.Count == 0)
        {
            return CapabilityResult.Fail("No merge, rebase, cherry-pick or revert is in progress.", "no_operation_in_progress");
        }

        var operation = before.OperationsInProgress.FirstOrDefault();
        var args = operation switch
        {
            "rebase" => new[] { "rebase", "--abort" },
            "merge" => new[] { "merge", "--abort" },
            "cherry-pick" => new[] { "cherry-pick", "--abort" },
            "revert" => new[] { "revert", "--abort" },
            _ => null
        };
        if (args is null)
        {
            return CapabilityResult.Fail($"Aborting operation '{operation}' is not supported by this capability.", "unsupported_operation");
        }

        var outcome = await _git.RunAsync(repo.Root, args, cancellationToken: cancellationToken).ConfigureAwait(false);
        var afterRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var after = afterRead.Snapshot;
        if (!outcome.Succeeded)
        {
            return JsonOutput.Failed(
                $"Could not abort the {operation}: {GitRunner.DescribeFailure(outcome)}",
                "abort_failed",
                new { action = "abort", operation, status = after is null ? null : GitStatusJson.Project(after) });
        }

        return JsonOutput.Ok(new
        {
            action = "abort",
            completed = true,
            abortedOperation = operation,
            status = after is null ? null : GitStatusJson.Project(after),
            verification = new
            {
                completed = true,
                operationsInProgress = after?.OperationsInProgress ?? [],
                conflicts = after?.Conflicted.Count ?? 0,
                verified = after is not null && after.OperationsInProgress.Count == 0 && after.Conflicted.Count == 0
            }
        });
    }

    private async Task<CapabilityResult> SkipAsync(GitRepository repo, bool confirm, CancellationToken cancellationToken)
    {
        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Skipping a commit during rebase/cherry-pick/revert discards that commit's changes. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var beforeRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (beforeRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {beforeRead.Error}", "git_status_failed");
        }

        var before = beforeRead.Snapshot;
        var operation = before.OperationsInProgress.FirstOrDefault(item => item is "rebase" or "cherry-pick" or "revert");
        if (operation is null)
        {
            return CapabilityResult.Fail("No rebase, cherry-pick or revert is in progress to skip.", "no_operation_in_progress");
        }

        var args = new[] { operation, "--skip" };
        var outcome = await _git.RunAsync(repo.Root, args, cancellationToken: cancellationToken).ConfigureAwait(false);
        var afterRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var after = afterRead.Snapshot;
        if (after is not null && after.Conflicted.Count > 0)
        {
            return ConflictResult(operation, null, after);
        }

        if (!outcome.Succeeded)
        {
            return JsonOutput.Failed(
                $"Could not skip during {operation}: {GitRunner.DescribeFailure(outcome)}",
                "skip_failed",
                new { action = "skip", operation, stderr = GitRunner.Truncate(outcome.StandardError.Trim(), 2000), status = after is null ? null : GitStatusJson.Project(after) });
        }

        return JsonOutput.Ok(new
        {
            action = "skip",
            completed = true,
            operation,
            previousHead = before.HeadCommit,
            head = after?.HeadCommit,
            status = after is null ? null : GitStatusJson.Project(after),
            verification = new
            {
                completed = true,
                conflicts = after?.Conflicted.Count ?? 0,
                operationsInProgress = after?.OperationsInProgress ?? []
            }
        });
    }

    private static CapabilityResult? CheckCanStart(GitStatusSnapshot before)
    {
        if (before.OperationsInProgress.Count > 0)
        {
            return JsonOutput.Failed(
                $"A Git operation is already in progress ({string.Join(", ", before.OperationsInProgress)}). Continue or abort it first.",
                "operation_in_progress",
                new { operationsInProgress = before.OperationsInProgress, status = GitStatusJson.Project(before) });
        }

        if (before.HasTrackedChanges)
        {
            return JsonOutput.Failed(
                "The working tree has staged or unstaged changes. Commit, stash or discard them before starting a merge or rebase so unrelated work is not mixed in.",
                "working_tree_dirty",
                new { status = GitStatusJson.Project(before) });
        }

        return null;
    }

    private static CapabilityResult ConflictResult(string operation, string? reference, GitStatusSnapshot status)
    {
        var nextSteps = operation == "rebase"
            ? new[]
            {
                "Inspect conflicts with vcs.conflicts.inspect.",
                "Edit files to resolve conflicts, then mark them resolved with vcs.conflicts.resolve action=stage.",
                "Continue with vcs.integrate action=continue, or abort with vcs.integrate action=abort and confirm=true."
            }
            : new[]
            {
                "Inspect conflicts with vcs.conflicts.inspect.",
                "Edit files or use vcs.conflicts.resolve action=take_ours/take_theirs only when one side is definitively correct, then stage resolved files.",
                "Continue with vcs.integrate action=continue (or finish with vcs.commit.create), or abort with vcs.integrate action=abort and confirm=true."
            };

        return JsonOutput.Ok(new
        {
            action = operation,
            completed = false,
            outcome = "conflicts",
            @ref = reference,
            conflicts = status.Conflicted,
            operationsInProgress = status.OperationsInProgress,
            status = GitStatusJson.Project(status),
            nextSteps
        });
    }
}
