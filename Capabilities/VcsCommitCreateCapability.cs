using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Creates a Git commit after deterministic validation: optional path staging or stage-all,
/// commit-message validation, Git identity verification, staged-change inspection and post-commit
/// verification of the new HEAD and remaining working-tree state. Hooks run unless explicitly disabled.
/// </summary>
public sealed class VcsCommitCreateCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.commit.create";

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsCommitCreateCapability() : this(new GitRunner())
    {
    }

    internal VcsCommitCreateCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the commit creation capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Create Git Commit",
        Description =
            "Creates a commit from staged changes or explicitly listed paths (or stage_all=true). Validates the commit message against " +
            "repository style, verifies Git identity and staged content, runs hooks unless no_verify=true, and returns the new commit with " +
            "post-commit working-tree verification.",
        Tags = ["vcs", "git", "commit", "write", "stage", "verify"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["commit"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.ProcessExecution],
        Skills = ["vcs-atomic-commits", "vcs-commit-messages", "vcs-procedure-create-commit", "vcs-review-changes"],
        Requires = [VcsStatusCapability.CapabilityId, VcsCommitValidateCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["message"],
              "properties": {
                "message": {
                  "type": "string",
                  "description": "Complete commit message (subject, optional body and trailers)."
                },
                "paths": {
                  "oneOf": [
                    { "type": "string" },
                    { "type": "array", "items": { "type": "string" } }
                  ],
                  "description": "Optional repository-relative paths to stage before committing (git add -- <paths>)."
                },
                "stage_all": {
                  "type": "boolean",
                  "description": "Stage all changes including untracked files (git add -A). Use only when every change belongs in this commit. Defaults to false."
                },
                "convention": {
                  "type": "string",
                  "enum": ["auto", "conventional", "plain"],
                  "description": "Commit-message validation convention. Defaults to auto."
                },
                "no_verify": {
                  "type": "boolean",
                  "description": "Bypass Git hooks with --no-verify. Discouraged; only when the user explicitly requests it. Defaults to false."
                }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Validates inputs, commits staged changes and verifies the result.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string message;
        IReadOnlyList<string> rawPaths;
        bool stageAll;
        string convention;
        bool noVerify;
        try
        {
            message = CapabilityArguments.GetRequiredString(invocation.Arguments, "message");
            rawPaths = CapabilityArguments.GetOptionalStringList(invocation.Arguments, "paths");
            stageAll = CapabilityArguments.GetOptionalBool(invocation.Arguments, "stage_all", false);
            convention = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "convention", "auto", "auto", "conventional", "plain");
            noVerify = CapabilityArguments.GetOptionalBool(invocation.Arguments, "no_verify", false);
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
        var initialStatusRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (initialStatusRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {initialStatusRead.Error}", "git_status_failed");
        }

        var initialStatus = initialStatusRead.Snapshot;
        if (initialStatus.Conflicted.Count > 0)
        {
            return JsonOutput.Failed(
                "Unresolved conflicts exist. Resolve the conflicts, mark the files resolved and continue the in-progress operation before committing.",
                "unresolved_conflicts",
                new { conflicts = initialStatus.Conflicted, operationsInProgress = initialStatus.OperationsInProgress });
        }

        var validation = CommitMessageValidator.Validate(message, convention);
        if (!validation.Valid)
        {
            var summary = string.Join("; ", validation.Errors.Select(issue => issue.Message));
            return JsonOutput.Failed($"Commit message is not valid: {summary}", "commit_message_invalid", new { validation = validation.ToJson() });
        }

        var identity = await VerifyIdentityAsync(repo, cancellationToken).ConfigureAwait(false);
        if (identity is not null)
        {
            return CapabilityResult.Fail(identity, "git_identity_missing");
        }

        var warnings = new List<string>();
        IReadOnlyList<string> stagedPaths = [];
        if (rawPaths.Count > 0 || stageAll)
        {
            if (rawPaths.Count > 0)
            {
                IReadOnlyList<string> resolvedPaths;
                try
                {
                    resolvedPaths = RepoPath.ResolveRepositoryPaths(repo.Root, rawPaths, "paths");
                }
                catch (ArgumentException ex)
                {
                    return CapabilityResult.Fail(ex.Message, "invalid_arguments");
                }

                var addOutcome = await _git.RunAsync(repo.Root, ["add", "--", .. resolvedPaths], cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!addOutcome.Succeeded)
                {
                    return GitErrors.CommandFailed(addOutcome, "stage_failed");
                }
            }

            if (stageAll)
            {
                var addAllOutcome = await _git.RunAsync(repo.Root, ["add", "-A"], cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!addAllOutcome.Succeeded)
                {
                    return GitErrors.CommandFailed(addAllOutcome, "stage_failed");
                }
            }
        }

        var stagedStatusRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (stagedStatusRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {stagedStatusRead.Error}", "git_status_failed");
        }

        var stagedStatus = stagedStatusRead.Snapshot;
        if (stagedStatus.Conflicted.Count > 0)
        {
            return JsonOutput.Failed(
                "Unresolved conflicts exist after staging. Mark only resolved files and continue the operation before committing.",
                "unresolved_conflicts",
                new { conflicts = stagedStatus.Conflicted, operationsInProgress = stagedStatus.OperationsInProgress });
        }

        if (stagedStatus.Staged.Count == 0)
        {
            return JsonOutput.Failed(
                "Nothing is staged for commit. Provide paths, set stage_all=true when every change belongs in the commit, or stage changes explicitly.",
                "nothing_staged",
                new { status = GitStatusJson.Project(stagedStatus) });
        }

        stagedPaths = stagedStatus.Staged.Select(item => item.Path).Distinct(StringComparer.Ordinal).ToList();
        var stagedRiskFindings = DiffRiskAnalyzer.Analyze(
            stagedStatus.Staged.Select(item => new GitChangedFile(item.Path, item.Status, item.OriginalPath, null, null, false)).ToList(),
            string.Empty,
            maxFindings: 20);
        foreach (var finding in stagedRiskFindings)
        {
            warnings.Add($"{finding.Rule}: {finding.Message} {finding.Suggestion}".Trim());
        }

        if (noVerify)
        {
            warnings.Add("Git hooks were bypassed with no_verify=true.");
        }

        var beforeHead = await TryResolveHeadAsync(repo, cancellationToken).ConfigureAwait(false);
        var normalizedMessage = message.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n') + "\n";
        var commitArgs = new List<string> { "commit", "-F", "-" };
        if (noVerify)
        {
            commitArgs.Add("--no-verify");
        }

        var commitOutcome = await _git.RunAsync(repo.Root, commitArgs, normalizedMessage, cancellationToken: cancellationToken).ConfigureAwait(false);
        var afterStatusRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        var afterStatus = afterStatusRead.Snapshot;

        if (!commitOutcome.Succeeded)
        {
            return JsonOutput.Failed(
                $"Git commit failed: {GitRunner.DescribeFailure(commitOutcome)}",
                "commit_failed",
                new
                {
                    stderr = GitRunner.Truncate(commitOutcome.StandardError.Trim(), 2000),
                    stdout = GitRunner.Truncate(commitOutcome.StandardOutput.Trim(), 2000),
                    status = afterStatus is null ? null : GitStatusJson.Project(afterStatus),
                    hints = new[]
                    {
                        "Check failing pre-commit or commit-msg hooks and fix the reported issue.",
                        "Verify Git user.name and user.email are configured.",
                        "Do not use no_verify=true unless the user explicitly approves bypassing hooks."
                    }
                });
        }

        var commitInfoOutcome = await _git.RunAsync(repo.Root, ["log", "-1", "--format=%H%x1f%h%x1f%s"], cancellationToken: cancellationToken).ConfigureAwait(false);
        var fields = commitInfoOutcome.Succeeded ? commitInfoOutcome.StandardOutput.Trim().Split('\x1f') : [];
        var afterHead = fields.Length > 0 ? fields[0] : await TryResolveHeadAsync(repo, cancellationToken).ConfigureAwait(false);
        var headChanged = afterHead is not null && !string.Equals(beforeHead, afterHead, StringComparison.Ordinal);
        if (!headChanged)
        {
            return JsonOutput.Failed(
                "Git reported success but HEAD did not advance to a new commit.",
                "commit_verification_failed",
                new { beforeHead, afterHead, status = afterStatus is null ? null : GitStatusJson.Project(afterStatus) });
        }

        var payload = new
        {
            committed = true,
            commit = new
            {
                hash = afterHead,
                shortHash = fields.Length > 1 ? fields[1] : null,
                subject = fields.Length > 2 ? fields[2] : validation.Parsed.Description ?? message.Split('\n')[0],
                parent = beforeHead,
                files = stagedPaths
            },
            validation = new
            {
                convention = validation.Convention,
                valid = validation.Valid,
                warnings = validation.Warnings.Select(issue => issue.Message).ToList()
            },
            status = afterStatus is null ? null : GitStatusJson.Project(afterStatus),
            verification = new
            {
                headChanged,
                committed = true,
                clean = afterStatus?.Clean ?? false,
                remainingStaged = afterStatus?.Staged.Count ?? 0,
                remainingUnstaged = afterStatus?.Unstaged.Count ?? 0,
                remainingUntracked = afterStatus?.Untracked.Count ?? 0
            },
            warnings
        };

        return JsonOutput.Ok(payload, warnings);
    }

    private async Task<string?> VerifyIdentityAsync(GitRepository repo, CancellationToken cancellationToken)
    {
        var name = await _git.RunAsync(repo.Root, ["config", "--get", "user.name"], cancellationToken: cancellationToken).ConfigureAwait(false);
        var email = await _git.RunAsync(repo.Root, ["config", "--get", "user.email"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!name.Started || !email.Started)
        {
            return "Git is not available to verify commit identity.";
        }

        var missing = new List<string>();
        if (!name.Succeeded || string.IsNullOrWhiteSpace(name.StandardOutput))
        {
            missing.Add("user.name");
        }

        if (!email.Succeeded || string.IsNullOrWhiteSpace(email.StandardOutput))
        {
            missing.Add("user.email");
        }

        return missing.Count == 0
            ? null
            : $"Git identity is not configured ({string.Join(", ", missing)}). Configure it in Git before committing (for example git config user.name and git config user.email).";
    }

    private async Task<string?> TryResolveHeadAsync(GitRepository repo, CancellationToken cancellationToken)
    {
        var outcome = await _git.RunAsync(repo.Root, ["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken: cancellationToken).ConfigureAwait(false);
        return outcome.Succeeded ? outcome.StandardOutput.Trim() : null;
    }
}
