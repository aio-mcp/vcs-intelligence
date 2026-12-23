using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Manages the Git stash stack: lists stash entries, pushes tracked changes (optionally including untracked files),
/// applies or pops entries (reporting conflicts as structured state) and drops entries only with explicit confirmation.
/// </summary>
public sealed class VcsStashManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.stash.manage";

    private static readonly string[] Actions = ["list", "push", "pop", "apply", "drop"];

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsStashManageCapability() : this(new GitRunner())
    {
    }

    internal VcsStashManageCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the stash management capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage Git Stash",
        Description =
            "Lists stash entries, saves current changes to the stash (optionally including untracked files), applies or pops a stash " +
            "(returning structured conflict state when pop/apply conflicts), or drops a stash entry (requires confirm=true).",
        Tags = ["vcs", "git", "stash", "recover", "shelve", "write"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["stash"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.ProcessExecution],
        Skills = ["vcs-safety-and-recovery", "vcs-procedure-recover-git", "vcs-git-fundamentals"],
        Requires = [VcsStatusCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["list", "push", "pop", "apply", "drop"], "description": "Stash operation." },
                "message": { "type": "string", "description": "Optional description for action=push." },
                "include_untracked": { "type": "boolean", "description": "For push: also stash untracked files (-u). Defaults to false." },
                "index": { "type": "integer", "minimum": 0, "maximum": 10000, "description": "Zero-based stash entry index (stash@{index}) for pop/apply/drop. Defaults to 0." },
                "confirm": { "type": "boolean", "description": "Explicit user approval required for drop. Defaults to false." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested stash operation.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        string? message;
        bool includeUntracked;
        int index;
        bool confirm;
        try
        {
            var rawAction = CapabilityArguments.GetRequiredString(invocation.Arguments, "action");
            action = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            message = CapabilityArguments.GetOptionalString(invocation.Arguments, "message")?.Trim();
            includeUntracked = CapabilityArguments.GetOptionalBool(invocation.Arguments, "include_untracked", false);
            index = CapabilityArguments.GetOptionalInt(invocation.Arguments, "index", 0, 0, 10000);
            confirm = CapabilityArguments.GetOptionalBool(invocation.Arguments, "confirm", false);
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
        return action switch
        {
            "list" => await ListAsync(repo, cancellationToken).ConfigureAwait(false),
            "push" => await PushAsync(repo, message, includeUntracked, cancellationToken).ConfigureAwait(false),
            "pop" => await RestoreAsync(repo, index, dropAfter: true, cancellationToken).ConfigureAwait(false),
            "apply" => await RestoreAsync(repo, index, dropAfter: false, cancellationToken).ConfigureAwait(false),
            "drop" => await DropAsync(repo, index, confirm, cancellationToken).ConfigureAwait(false),
            _ => CapabilityResult.Fail($"Unsupported stash action '{action}'.", "invalid_arguments")
        };
    }

    private async Task<CapabilityResult> ListAsync(GitRepository repo, CancellationToken cancellationToken)
    {
        var (stashes, error) = await ReadStashesAsync(repo, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return CapabilityResult.Fail(error, "stash_list_failed");
        }

        return JsonOutput.Ok(new { action = "list", count = stashes.Count, stashes });
    }

    private async Task<CapabilityResult> PushAsync(
        GitRepository repo,
        string? message,
        bool includeUntracked,
        CancellationToken cancellationToken)
    {
        var before = await ReadStashesAsync(repo, cancellationToken).ConfigureAwait(false);
        if (before.Error is not null)
        {
            return CapabilityResult.Fail(before.Error, "stash_list_failed");
        }

        var args = new List<string> { "stash", "push" };
        if (includeUntracked)
        {
            args.Add("-u");
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            args.Add("-m");
            args.Add(message);
        }

        var outcome = await _git.RunAsync(repo.Root, args, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "stash_push_failed");
        }

        var after = await ReadStashesAsync(repo, cancellationToken).ConfigureAwait(false);
        if (after.Error is not null)
        {
            return CapabilityResult.Fail(after.Error, "stash_list_failed");
        }

        var stashed = after.Stashes.Count > before.Stashes.Count;
        if (!stashed)
        {
            return JsonOutput.Ok(new
            {
                action = "push",
                stashed = false,
                reason = "no_local_changes",
                stashCount = after.Stashes.Count,
                stashes = after.Stashes,
                verification = new { stashed = false, stashCount = after.Stashes.Count }
            });
        }

        return JsonOutput.Ok(new
        {
            action = "push",
            stashed = true,
            stash = after.Stashes.FirstOrDefault(),
            stashCount = after.Stashes.Count,
            stashes = after.Stashes,
            includedUntracked = includeUntracked,
            verification = new { stashed = true, stashCount = after.Stashes.Count }
        });
    }

    private async Task<CapabilityResult> RestoreAsync(GitRepository repo, int index, bool dropAfter, CancellationToken cancellationToken)
    {
        var action = dropAfter ? "pop" : "apply";
        var before = await ReadStashesAsync(repo, cancellationToken).ConfigureAwait(false);
        if (before.Error is not null)
        {
            return CapabilityResult.Fail(before.Error, "stash_list_failed");
        }

        if (index >= before.Stashes.Count)
        {
            return JsonOutput.Failed(
                $"Stash entry stash@{{{index}}} does not exist. Available entries: {before.Stashes.Count}.",
                "stash_not_found",
                new { action, index, stashes = before.Stashes });
        }

        var outcome = await _git.RunAsync(repo.Root, ["stash", action, $"stash@{{{index}}}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        var afterStatusRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var status = afterStatusRead.Snapshot;

        if (status is not null && status.Conflicted.Count > 0)
        {
            return JsonOutput.Ok(new
            {
                action,
                completed = false,
                outcome = "conflicts",
                index,
                conflicts = status.Conflicted,
                dropped = false,
                status = GitStatusJson.Project(status),
                nextSteps = new[]
                {
                    "Inspect conflicts with vcs.conflicts.inspect.",
                    "Resolve each conflicted file and stage it with vcs.conflicts.resolve action=stage.",
                    dropAfter
                        ? "After resolving, the stash entry was not dropped automatically; verify the working tree and drop it with vcs.stash.manage action=drop and confirm=true."
                        : "After resolving, commit or stash the resolved changes."
                }
            });
        }

        if (!outcome.Succeeded)
        {
            return JsonOutput.Failed(
                $"Git stash {action} failed: {GitRunner.DescribeFailure(outcome)}",
                "stash_restore_failed",
                new { action, index, stderr = GitRunner.Truncate(outcome.StandardError.Trim(), 2000), status = status is null ? null : GitStatusJson.Project(status) });
        }

        var after = await ReadStashesAsync(repo, cancellationToken).ConfigureAwait(false);
        var countDecreased = dropAfter && after.Stashes.Count == before.Stashes.Count - 1;
        return JsonOutput.Ok(new
        {
            action,
            completed = true,
            outcome = "restored",
            index,
            dropped = dropAfter,
            restored = true,
            stashCount = after.Stashes.Count,
            stashes = after.Stashes,
            status = status is null ? null : GitStatusJson.Project(status),
            verification = new
            {
                restored = true,
                dropped = dropAfter,
                stashCount = after.Stashes.Count,
                countDecreased = dropAfter ? (bool?)countDecreased : null,
                conflicts = status?.Conflicted.Count ?? 0,
                verified = status is not null && status.Conflicted.Count == 0
            }
        });
    }

    private async Task<CapabilityResult> DropAsync(GitRepository repo, int index, bool confirm, CancellationToken cancellationToken)
    {
        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Dropping a stash permanently discards it. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var before = await ReadStashesAsync(repo, cancellationToken).ConfigureAwait(false);
        if (before.Error is not null)
        {
            return CapabilityResult.Fail(before.Error, "stash_list_failed");
        }

        if (index >= before.Stashes.Count)
        {
            return JsonOutput.Failed($"Stash entry stash@{{{index}}} does not exist.", "stash_not_found", new { index, stashes = before.Stashes });
        }

        var outcome = await _git.RunAsync(repo.Root, ["stash", "drop", $"stash@{{{index}}}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "stash_drop_failed");
        }

        var after = await ReadStashesAsync(repo, cancellationToken).ConfigureAwait(false);
        var dropped = after.Stashes.Count == before.Stashes.Count - 1;
        return JsonOutput.Ok(new
        {
            action = "drop",
            droppedStash = $"stash@{{{index}}}",
            stashCount = after.Stashes.Count,
            stashes = after.Stashes,
            verification = new { dropped, stashCount = after.Stashes.Count, verified = dropped }
        });
    }

    private async Task<(IReadOnlyList<StashEntry> Stashes, string? Error)> ReadStashesAsync(GitRepository repo, CancellationToken cancellationToken)
    {
        var outcome = await _git.RunAsync(repo.Root, ["stash", "list", "--format=%gd%x00%H%x00%gs%x00%ci"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Started)
        {
            return ([], $"Git is not available: {outcome.StartError}. Install Git and ensure it is on PATH.");
        }

        if (!outcome.Succeeded)
        {
            return ([], GitRunner.DescribeFailure(outcome));
        }

        var entries = new List<StashEntry>();
        foreach (var line in GitRunner.Lines(outcome.StandardOutput))
        {
            var fields = line.Split('\0');
            if (fields.Length >= 4)
            {
                entries.Add(new StashEntry(fields[0], fields[1], fields[2], fields[3]));
            }
        }

        return (entries, null);
    }
}

/// <summary>A parsed Git stash entry.</summary>
internal sealed record StashEntry(string Ref, string Hash, string Subject, string Date);
