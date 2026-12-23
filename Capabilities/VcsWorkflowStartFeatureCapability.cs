using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Deterministic start-of-task workflow composed from existing core capabilities:
/// repository.inspect -> status.inspect -> branch.manage(create). It refuses to branch when an operation is in progress
/// or tracked changes exist, allowing untracked files with a warning, then verifies the new branch is checked out.
/// </summary>
public sealed class VcsWorkflowStartFeatureCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.workflow.start-feature";

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsWorkflowStartFeatureCapability() : this(new GitRunner())
    {
    }

    internal VcsWorkflowStartFeatureCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the composite feature-start workflow capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Start Feature Branch Workflow",
        Description =
            "Starts an isolated feature branch safely by composing vcs.repository.inspect, vcs.status.inspect and vcs.branch.manage create. " +
            "Blocks when an operation is in progress or tracked changes exist, warns about untracked files, and verifies the resulting branch state.",
        Tags = ["vcs", "git", "workflow", "feature", "branch", "procedure", "write"],
        Categories = ["vcs", "git", "software.version-control", "software.version-control.procedures"],
        Inputs = ["project"],
        Outputs = ["workflow-result"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.ProcessExecution],
        Skills = ["vcs-feature-workflow", "vcs-procedure-start-task", "vcs-procedure-feature-branch", "vcs-branching-strategies"],
        Requires = [VcsRepositoryInspectCapability.CapabilityId, VcsStatusCapability.CapabilityId, VcsBranchManageCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["branch"],
              "properties": {
                "branch": { "type": "string", "description": "New feature branch name, for example feature/issue-123-short-description." },
                "base": { "type": "string", "description": "Optional commit or ref to branch from. Defaults to the current HEAD." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Runs the feature-start workflow.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string branch;
        string? baseRef;
        try
        {
            branch = CapabilityArguments.GetRequiredString(invocation.Arguments, "branch");
            baseRef = CapabilityArguments.GetOptionalString(invocation.Arguments, "base")?.Trim();
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var branchError = GitRefValidator.ValidateBranchOrTagName(branch, "branch");
        if (branchError is not null)
        {
            return CapabilityResult.Fail(branchError, "invalid_arguments");
        }

        if (!string.IsNullOrWhiteSpace(baseRef))
        {
            var baseError = GitRefValidator.ValidateRevision(baseRef, "base");
            if (baseError is not null)
            {
                return CapabilityResult.Fail(baseError, "invalid_arguments");
            }
        }

        var execution = invocation.Execution;
        if (execution is null)
        {
            return CapabilityResult.Fail("This composite workflow requires an active AIO-MCP execution context.", "execution_context_unavailable");
        }

        var inspect = await execution.InvokeAsync(VcsRepositoryInspectCapability.CapabilityId, AioJson.FromObject(new { }), cancellationToken).ConfigureAwait(false);
        if (!inspect.Success)
        {
            return new CapabilityResult
            {
                Success = false,
                Error = $"Repository inspection failed before starting the branch: {inspect.Error}",
                ErrorCode = inspect.ErrorCode ?? "repository_inspect_failed",
                Output = inspect.Output?.DeepClone()
            };
        }

        var operations = inspect.Output?["operationsInProgress"] as JsonArray;
        if (operations is { Count: > 0 })
        {
            return JsonOutput.Failed(
                $"Cannot start a feature branch while a Git operation is in progress ({string.Join(", ", operations.Select(node => node?.ToString()))}). Finish or abort it first.",
                "operation_in_progress",
                new { operationsInProgress = operations.DeepClone() });
        }

        var statusResult = await execution.InvokeAsync(VcsStatusCapability.CapabilityId, AioJson.FromObject(new { }), cancellationToken).ConfigureAwait(false);
        if (!statusResult.Success)
        {
            return new CapabilityResult
            {
                Success = false,
                Error = $"Status inspection failed before starting the branch: {statusResult.Error}",
                ErrorCode = statusResult.ErrorCode ?? "git_status_failed",
                Output = statusResult.Output?.DeepClone()
            };
        }

        var status = statusResult.Output?["status"];
        var previousBranch = status?["branch"]?.GetValue<string>();
        var staged = status?["staged"] as JsonArray;
        var unstaged = status?["unstaged"] as JsonArray;
        var conflicted = status?["conflicted"] as JsonArray;
        var untracked = status?["untracked"] as JsonArray;
        if ((staged?.Count ?? 0) > 0 || (unstaged?.Count ?? 0) > 0 || (conflicted?.Count ?? 0) > 0)
        {
            return JsonOutput.Failed(
                "The working tree has staged, unstaged or conflicted changes. Commit or stash them before starting a new feature branch so unrelated work is not mixed into the new branch.",
                "working_tree_dirty",
                new { status = status?.DeepClone() });
        }

        var warnings = new List<string>();
        if ((untracked?.Count ?? 0) > 0)
        {
            warnings.Add($"{untracked!.Count} untracked file(s) are present; they will remain untracked on the new branch. Review them before committing.");
        }

        if (!string.IsNullOrWhiteSpace(baseRef))
        {
            var verifyBase = await _git.RunAsync(
                inspect.Output?["repository"]?["root"]?.GetValue<string>() ?? invocation.Services.Project.RootPath,
                ["rev-parse", "--verify", "--quiet", baseRef + "^{commit}"],
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!verifyBase.Started)
            {
                return GitErrors.GitUnavailable(verifyBase);
            }

            if (!verifyBase.Succeeded)
            {
                return CapabilityResult.Fail($"Base revision '{baseRef}' does not resolve to a commit.", "invalid_revision");
            }
        }

        var createArgs = new Dictionary<string, object?>
        {
            ["action"] = "create",
            ["name"] = branch,
            ["switch"] = true
        };
        if (!string.IsNullOrWhiteSpace(baseRef))
        {
            createArgs["start_point"] = baseRef;
        }

        var createResult = await execution.InvokeAsync(
            VcsBranchManageCapability.CapabilityId,
            AioJson.FromObject(createArgs),
            cancellationToken).ConfigureAwait(false);
        if (!createResult.Success)
        {
            return new CapabilityResult
            {
                Success = false,
                Error = createResult.Error ?? $"Could not create branch '{branch}'.",
                ErrorCode = createResult.ErrorCode ?? "branch_create_failed",
                Output = createResult.Output?.DeepClone()
            };
        }

        var verifyStatusResult = await execution.InvokeAsync(VcsStatusCapability.CapabilityId, AioJson.FromObject(new { }), cancellationToken).ConfigureAwait(false);
        var verifyStatus = verifyStatusResult.Output?["status"];
        var currentBranch = verifyStatus?["branch"]?.GetValue<string>();
        var onNewBranch = string.Equals(currentBranch, branch, StringComparison.Ordinal);
        if (!verifyStatusResult.Success || !onNewBranch)
        {
            return JsonOutput.Failed(
                $"Branch '{branch}' was created but verification did not confirm it is checked out.",
                "workflow_verification_failed",
                new
                {
                    branch,
                    previousBranch,
                    currentBranch,
                    create = createResult.Output?.DeepClone(),
                    status = verifyStatus?.DeepClone()
                });
        }

        return JsonOutput.Ok(new
        {
            started = true,
            branch,
            @base = string.IsNullOrWhiteSpace(baseRef) ? "HEAD" : baseRef,
            previousBranch,
            currentBranch,
            head = verifyStatus?["commit"]?.GetValue<string>(),
            status = verifyStatus?.DeepClone(),
            verification = new
            {
                onNewBranch,
                branchExists = createResult.Output?["verification"]?["branchExists"]?.GetValue<bool>() ?? false,
                clean = verifyStatus?["clean"]?.GetValue<bool>() ?? false,
                verified = onNewBranch
            },
            warnings,
            nextSteps = new[]
            {
                "Implement the change in small coherent steps, coordinating code edits with CodeIntelligence.",
                "Review changes with vcs.changes.review and run the relevant tests.",
                "Create focused commits with vcs.commit.create using the repository's commit conventions.",
                "Prepare the change for review with vcs.diff.inspect scope=branch and the vendor pull/merge request capabilities."
            }
        }, warnings);
    }
}
