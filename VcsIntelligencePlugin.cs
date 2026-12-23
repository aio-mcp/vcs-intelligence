using AIO.Sdk;
using AIO.Sdk.Categories;
using AioMcp.Plugins.VcsIntelligence.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Context;
using AioMcp.Plugins.VcsIntelligence.Skills;

namespace AioMcp.Plugins.VcsIntelligence;

/// <summary>
/// AIO MCP plugin entry point for the core version-control suite. Registers the Git capabilities,
/// engineering skills and procedures, and repository context provider. Vendor platforms are provided
/// by separate extension plugins (aio.vcs-intelligence.github and aio.vcs-intelligence.gitlab).
/// </summary>
public sealed class VcsIntelligencePlugin : IAioPlugin
{
    /// <summary>Registers the core VCS categories, capabilities, skills and context provider.</summary>
    /// <param name="builder">The host plugin builder.</param>
    public void Configure(IPluginBuilder builder)
    {
        var skills = VcsSkillCatalog.DescribeAll();
        var procedureSkillIds = skills
            .Where(skill => skill.Categories.Contains("procedure", StringComparer.Ordinal))
            .Select(skill => skill.Id)
            .ToList();
        var allSkillIds = skills.Select(skill => skill.Id).ToList();

        var capabilityIds = new[]
        {
            VcsRepositoryInspectCapability.CapabilityId,
            VcsStatusCapability.CapabilityId,
            VcsBranchManageCapability.CapabilityId,
            VcsDiffInspectCapability.CapabilityId,
            VcsReviewChangesCapability.CapabilityId,
            VcsCommitValidateCapability.CapabilityId,
            VcsCommitCreateCapability.CapabilityId,
            VcsRemoteManageCapability.CapabilityId,
            VcsSyncCapability.CapabilityId,
            VcsIntegrateCapability.CapabilityId,
            VcsConflictInspectCapability.CapabilityId,
            VcsConflictResolveCapability.CapabilityId,
            VcsHistoryInspectCapability.CapabilityId,
            VcsTagManageCapability.CapabilityId,
            VcsStashManageCapability.CapabilityId,
            VcsIgnoreManageCapability.CapabilityId,
            VcsWorkflowStartFeatureCapability.CapabilityId
        };

        var provider = new VcsRepositoryContextProvider();
        builder
            .AddCategory(new TaskCategoryDescriptor
            {
                Id = "software.version-control",
                Name = "Version Control (Git)",
                Description =
                    "Professional version-control practice and deterministic Git tooling: repository discovery, working-tree status, " +
                    "safe branching, atomic commits, diff review, merge/rebase and conflict handling, history, tags, stash, remotes, " +
                    "ignore management and synchronisation. Vendor platforms extend this category through separate composable plugins.",
                Tags =
                [
                    "vcs", "git", "version-control", "repository", "branch", "commit", "diff", "review",
                    "merge", "rebase", "conflict", "release", "tag", "sync", "stash", "gitignore"
                ],
                Capabilities = capabilityIds,
                Skills = allSkillIds,
                Examples =
                [
                    "Inspect this repository and start a feature branch",
                    "Review my staged changes before committing",
                    "Create a conventional commit with only the relevant files",
                    "Resolve merge conflicts and continue the rebase",
                    "Prepare a release tag and push it to the remote",
                    "Recover work after an accidental reset or bad rebase"
                ]
            })
            .AddCategory(new TaskCategoryDescriptor
            {
                Id = "software.version-control.procedures",
                Name = "Version Control Procedures",
                Description =
                    "Reusable, multi-step version-control procedures with prerequisites, composed capabilities, expected outcomes, " +
                    "verification steps and limitations. Load the matching procedure when a workflow spans several Git operations.",
                Parent = "software.version-control",
                Tags = ["vcs", "git", "procedures", "workflow", "feature", "commit", "review", "release", "recovery"],
                Capabilities = capabilityIds,
                Skills = procedureSkillIds,
                Examples =
                [
                    "Start a new development task safely",
                    "Prepare and review changes for a pull request",
                    "Synchronise a branch with the remote and resolve conflicts",
                    "Prepare and publish a release",
                    "Recover from a common Git mistake"
                ]
            })
            .AddContextProvider(provider.Describe(), provider.ProvideAsync)
            .AddCapability<VcsRepositoryInspectCapability>()
            .AddCapability<VcsStatusCapability>()
            .AddCapability<VcsBranchManageCapability>()
            .AddCapability<VcsDiffInspectCapability>()
            .AddCapability<VcsReviewChangesCapability>()
            .AddCapability<VcsCommitValidateCapability>()
            .AddCapability<VcsCommitCreateCapability>()
            .AddCapability<VcsRemoteManageCapability>()
            .AddCapability<VcsSyncCapability>()
            .AddCapability<VcsIntegrateCapability>()
            .AddCapability<VcsConflictInspectCapability>()
            .AddCapability<VcsConflictResolveCapability>()
            .AddCapability<VcsHistoryInspectCapability>()
            .AddCapability<VcsTagManageCapability>()
            .AddCapability<VcsStashManageCapability>()
            .AddCapability<VcsIgnoreManageCapability>()
            .AddCapability<VcsWorkflowStartFeatureCapability>();

        foreach (var skill in skills)
        {
            builder.AddSkill(skill);
        }
    }
}
