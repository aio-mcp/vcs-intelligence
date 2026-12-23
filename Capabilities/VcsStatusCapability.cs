using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Returns the working tree and index state as structured data: current branch, tracking position,
/// staged and unstaged changes, untracked files, conflicts and in-progress operations.
/// </summary>
public sealed class VcsStatusCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.status.inspect";

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsStatusCapability() : this(new GitRunner())
    {
    }

    internal VcsStatusCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the status inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect Git Working Tree Status",
        Description =
            "Returns structured Git status: current branch and detached state, upstream and ahead/behind counts, " +
            "staged and unstaged changes, untracked files, unresolved conflicts and in-progress merge/rebase/cherry-pick/revert operations.",
        Tags = ["vcs", "git", "status", "working-tree", "inspect", "read", "conflicts"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["status"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.ProcessExecution],
        Skills = ["vcs-git-fundamentals", "vcs-review-changes", "vcs-conflict-resolution"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {},
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Inspects the working tree of the repository containing the project.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (repository, failure) = await GitRepositoryResolver.ResolveAsync(invocation.Services, _git, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var repo = repository!;
        var (snapshot, error) = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read Git status: {error}", "git_status_failed");
        }

        var payload = new JsonObject
        {
            ["repository"] = new JsonObject
            {
                ["root"] = repo.Root,
                ["projectRoot"] = repo.ProjectRoot
            },
            ["status"] = JsonOutput.From(GitStatusJson.Project(snapshot))
        };

        return CapabilityResult.Ok(payload);
    }
}
