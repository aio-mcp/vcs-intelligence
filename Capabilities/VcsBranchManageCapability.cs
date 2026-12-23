using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Manages local branches with deterministic validation and post-operation verification:
/// list local and remote-tracking branches, create (optionally from a start point), switch,
/// delete (merged-only unless force is explicitly confirmed) and rename.
/// </summary>
public sealed partial class VcsBranchManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.branch.manage";

    private static readonly string[] Actions = ["list", "create", "switch", "delete", "rename"];

    [GeneratedRegex(@"(?<ahead>ahead (?<aheadCount>\d+))|(?<behind>behind (?<behindCount>\d+))|(?<gone>gone)", RegexOptions.CultureInvariant)]
    private static partial Regex TrackRegex();

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsBranchManageCapability() : this(new GitRunner())
    {
    }

    internal VcsBranchManageCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the branch management capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage Git Branches",
        Description =
            "Lists local and remote-tracking branches or performs a validated branch operation: create (optionally from a start point), " +
            "switch, delete (safe unless force is explicitly confirmed) or rename. Returns post-operation verification state.",
        Tags = ["vcs", "git", "branch", "checkout", "switch", "rename", "delete", "write"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["branch-state"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.ProcessExecution],
        Skills = ["vcs-branching-strategies", "vcs-feature-workflow", "vcs-git-fundamentals"],
        Requires = [VcsStatusCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": {
                  "type": "string",
                  "enum": ["list", "create", "switch", "delete", "rename"],
                  "description": "Operation to perform."
                },
                "name": {
                  "type": "string",
                  "description": "Branch name for create/switch/delete/rename (source branch for rename)."
                },
                "new_name": {
                  "type": "string",
                  "description": "New branch name for rename."
                },
                "start_point": {
                  "type": "string",
                  "description": "Optional commit or ref to branch from when action is create. Defaults to HEAD."
                },
                "switch": {
                  "type": "boolean",
                  "description": "For create: switch to the new branch. Defaults to true."
                },
                "force": {
                  "type": "boolean",
                  "description": "For delete: delete even when the branch is not fully merged. Requires confirm=true. Defaults to false."
                },
                "confirm": {
                  "type": "boolean",
                  "description": "Explicit user approval for destructive actions (force deletion). Defaults to false."
                }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested branch operation.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        string? name;
        string? newName;
        string? startPoint;
        bool switchToBranch;
        bool force;
        bool confirm;
        try
        {
            var rawAction = CapabilityArguments.GetRequiredString(invocation.Arguments, "action");
            action = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            name = CapabilityArguments.GetOptionalString(invocation.Arguments, "name")?.Trim();
            newName = CapabilityArguments.GetOptionalString(invocation.Arguments, "new_name")?.Trim();
            startPoint = CapabilityArguments.GetOptionalString(invocation.Arguments, "start_point")?.Trim();
            switchToBranch = CapabilityArguments.GetOptionalBool(invocation.Arguments, "switch", true);
            force = CapabilityArguments.GetOptionalBool(invocation.Arguments, "force", false);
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
            "create" => await CreateAsync(repo, name, startPoint, switchToBranch, cancellationToken).ConfigureAwait(false),
            "switch" => await SwitchAsync(repo, name, cancellationToken).ConfigureAwait(false),
            "delete" => await DeleteAsync(repo, name, force, confirm, cancellationToken).ConfigureAwait(false),
            "rename" => await RenameAsync(repo, name, newName, cancellationToken).ConfigureAwait(false),
            _ => CapabilityResult.Fail($"Unsupported branch action '{action}'.", "invalid_arguments")
        };
    }

    private async Task<CapabilityResult> ListAsync(GitRepository repo, CancellationToken cancellationToken)
    {
        var outcome = await _git.RunAsync(
            repo.Root,
            [
                "for-each-ref",
                "--format=%(refname)%00%(refname:short)%00%(objectname:short)%00%(upstream:short)%00%(upstream:track)%00%(HEAD)%00%(subject)%00%(committerdate:iso-strict)%00%(symref)",
                "refs/heads",
                "refs/remotes"
            ],
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "branch_list_failed");
        }

        var local = new List<object>();
        var remote = new List<object>();
        string? current = null;

        foreach (var line in GitRunner.Lines(outcome.StandardOutput))
        {
            var fields = line.Split('\0');
            if (fields.Length < 9)
            {
                continue;
            }

            var fullRef = fields[0];
            var shortName = fields[1];
            var commit = fields[2];
            var upstream = NullIfEmpty(fields[3]);
            var track = fields[4];
            var isCurrent = fields[5].Trim() == "*";
            var subject = fields[6];
            var date = NullIfEmpty(fields[7]);
            var symref = fields[8];

            if (fullRef.StartsWith("refs/heads/", StringComparison.Ordinal))
            {
                ParseTrack(track, out var ahead, out var behind, out var gone);
                if (isCurrent)
                {
                    current = shortName;
                }

                local.Add(new
                {
                    name = shortName,
                    commit,
                    current = isCurrent,
                    upstream,
                    ahead,
                    behind,
                    upstreamGone = gone,
                    subject,
                    date
                });
            }
            else if (fullRef.StartsWith("refs/remotes/", StringComparison.Ordinal) && string.IsNullOrEmpty(symref))
            {
                remote.Add(new { name = shortName, commit, subject, date });
            }
        }

        return JsonOutput.Ok(new
        {
            action = "list",
            currentBranch = current,
            local,
            remote
        });
    }

    private async Task<CapabilityResult> CreateAsync(
        GitRepository repo,
        string? name,
        string? startPoint,
        bool switchToBranch,
        CancellationToken cancellationToken)
    {
        var nameError = GitRefValidator.ValidateBranchOrTagName(name, "name");
        if (nameError is not null)
        {
            return CapabilityResult.Fail(nameError, "invalid_arguments");
        }

        if (!string.IsNullOrWhiteSpace(startPoint))
        {
            var startError = GitRefValidator.ValidateRevision(startPoint, "start_point");
            if (startError is not null)
            {
                return CapabilityResult.Fail(startError, "invalid_arguments");
            }
        }

        var exists = await _git.RunAsync(repo.Root, ["show-ref", "--verify", "--quiet", $"refs/heads/{name}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!exists.Started)
        {
            return GitErrors.GitUnavailable(exists);
        }

        if (exists.Succeeded)
        {
            return CapabilityResult.Fail($"Branch '{name}' already exists.", "branch_exists");
        }

        var args = switchToBranch
            ? new List<string> { "switch", "-c", name! }
            : new List<string> { "branch", name! };
        if (!string.IsNullOrWhiteSpace(startPoint))
        {
            args.Add(startPoint);
        }

        var outcome = await _git.RunAsync(repo.Root, args, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "branch_create_failed");
        }

        var verify = await _git.RunAsync(repo.Root, ["show-ref", "--verify", "--quiet", $"refs/heads/{name}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        var statusRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var status = statusRead.Snapshot;
        var verified = verify.Succeeded && (!switchToBranch || string.Equals(status?.Branch, name, StringComparison.Ordinal));

        return JsonOutput.Ok(new
        {
            action = "create",
            branch = name,
            startPoint = string.IsNullOrWhiteSpace(startPoint) ? "HEAD" : startPoint,
            switched = switchToBranch,
            currentBranch = status?.Branch,
            commit = status?.HeadCommit,
            verification = new
            {
                branchExists = verify.Succeeded,
                onNewBranch = status is not null && string.Equals(status.Branch, name, StringComparison.Ordinal),
                verified
            }
        });
    }

    private async Task<CapabilityResult> SwitchAsync(GitRepository repo, string? name, CancellationToken cancellationToken)
    {
        var nameError = GitRefValidator.ValidateBranchOrTagName(name, "name");
        if (nameError is not null)
        {
            return CapabilityResult.Fail(nameError, "invalid_arguments");
        }

        var outcome = await _git.RunAsync(repo.Root, ["switch", name!], cancellationToken: cancellationToken).ConfigureAwait(false);
        var statusRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var status = statusRead.Snapshot;
        if (!outcome.Succeeded)
        {
            return JsonOutput.Failed(
                $"Could not switch to branch '{name}': {GitRunner.DescribeFailure(outcome)} Commit, stash or discard conflicting changes first, or resolve any operation in progress.",
                "branch_switch_failed",
                new
                {
                    action = "switch",
                    branch = name,
                    currentBranch = status?.Branch,
                    status = status is null ? null : GitStatusJson.Project(status)
                });
        }

        var verified = status is not null && string.Equals(status.Branch, name, StringComparison.Ordinal);
        return JsonOutput.Ok(new
        {
            action = "switch",
            branch = name,
            currentBranch = status?.Branch,
            commit = status?.HeadCommit,
            verification = new { onBranch = verified, verified }
        });
    }

    private async Task<CapabilityResult> DeleteAsync(
        GitRepository repo,
        string? name,
        bool force,
        bool confirm,
        CancellationToken cancellationToken)
    {
        var nameError = GitRefValidator.ValidateBranchOrTagName(name, "name");
        if (nameError is not null)
        {
            return CapabilityResult.Fail(nameError, "invalid_arguments");
        }

        if (force && !confirm)
        {
            return CapabilityResult.Fail(
                "Force-deleting a branch can discard unmerged commits. Obtain explicit user approval and call again with force=true and confirm=true.",
                "confirmation_required");
        }

        var statusRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var status = statusRead.Snapshot;
        if (status is not null && string.Equals(status.Branch, name, StringComparison.Ordinal))
        {
            return CapabilityResult.Fail($"Cannot delete the currently checked-out branch '{name}'. Switch to another branch first.", "cannot_delete_current_branch");
        }

        var exists = await _git.RunAsync(repo.Root, ["show-ref", "--verify", "--quiet", $"refs/heads/{name}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!exists.Started)
        {
            return GitErrors.GitUnavailable(exists);
        }

        if (!exists.Succeeded)
        {
            return CapabilityResult.Fail($"Branch '{name}' does not exist.", "branch_not_found");
        }

        var outcome = await _git.RunAsync(repo.Root, ["branch", force ? "-D" : "-d", name!], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return JsonOutput.Failed(
                $"Could not delete branch '{name}': {GitRunner.DescribeFailure(outcome)} A branch that is not fully merged requires force=true with confirm=true after explicit user approval.",
                "branch_delete_failed",
                new { action = "delete", branch = name, force });
        }

        var verify = await _git.RunAsync(repo.Root, ["show-ref", "--verify", "--quiet", $"refs/heads/{name}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        var deleted = !verify.Succeeded;
        return JsonOutput.Ok(new
        {
            action = "delete",
            branch = name,
            force,
            verification = new { deleted, verified = deleted }
        });
    }

    private async Task<CapabilityResult> RenameAsync(
        GitRepository repo,
        string? name,
        string? newName,
        CancellationToken cancellationToken)
    {
        var nameError = GitRefValidator.ValidateBranchOrTagName(name, "name");
        if (nameError is not null)
        {
            return CapabilityResult.Fail(nameError, "invalid_arguments");
        }

        var newNameError = GitRefValidator.ValidateBranchOrTagName(newName, "new_name");
        if (newNameError is not null)
        {
            return CapabilityResult.Fail(newNameError, "invalid_arguments");
        }

        if (string.Equals(name, newName, StringComparison.Ordinal))
        {
            return CapabilityResult.Fail("Argument 'new_name' must differ from 'name'.", "invalid_arguments");
        }

        var outcome = await _git.RunAsync(repo.Root, ["branch", "-m", name!, newName!], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "branch_rename_failed");
        }

        var exists = await _git.RunAsync(repo.Root, ["show-ref", "--verify", "--quiet", $"refs/heads/{newName}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        var statusRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        return JsonOutput.Ok(new
        {
            action = "rename",
            previousName = name,
            branch = newName,
            currentBranch = statusRead.Snapshot?.Branch,
            verification = new { renamedBranchExists = exists.Succeeded, verified = exists.Succeeded }
        });
    }

    private static void ParseTrack(string track, out int? ahead, out int? behind, out bool gone)
    {
        ahead = null;
        behind = null;
        gone = false;
        if (string.IsNullOrWhiteSpace(track))
        {
            return;
        }

        foreach (Match match in TrackRegex().Matches(track))
        {
            if (match.Groups["ahead"].Success && int.TryParse(match.Groups["aheadCount"].Value, out var aheadValue))
            {
                ahead = aheadValue;
            }
            else if (match.Groups["behind"].Success && int.TryParse(match.Groups["behindCount"].Value, out var behindValue))
            {
                behind = behindValue;
            }
            else if (match.Groups["gone"].Success)
            {
                gone = true;
            }
        }
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
