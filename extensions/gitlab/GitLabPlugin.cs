namespace AioMcp.Plugins.VcsIntelligence.GitLab;

/// <summary>
/// AIO MCP plugin entry point for the GitLab vendor extension. Depends on aio.vcs-intelligence for core
/// Git operations and registers GitLab-specific capabilities, skills and procedures in the
/// software.version-control.gitlab category.
/// </summary>
public sealed class GitLabPlugin : IAioPlugin
{
    /// <summary>Registers the GitLab category, capabilities and skills.</summary>
    /// <param name="builder">The host plugin builder.</param>
    public void Configure(IPluginBuilder builder)
    {
        var skills = GitLabSkillCatalog.DescribeAll();
        var capabilityIds = new[]
        {
            GitLabAuthStatusCapability.CapabilityId,
            GitLabProjectInspectCapability.CapabilityId,
            GitLabProjectManageCapability.CapabilityId,
            GitLabMergeRequestCreateCapability.CapabilityId,
            GitLabMergeRequestInspectCapability.CapabilityId,
            GitLabMergeRequestReviewCapability.CapabilityId,
            GitLabMergeRequestUpdateCapability.CapabilityId,
            GitLabMergeRequestMergeCapability.CapabilityId,
            GitLabPipelineInspectCapability.CapabilityId,
            GitLabPipelineManageCapability.CapabilityId,
            GitLabIssueManageCapability.CapabilityId,
            GitLabReleaseManageCapability.CapabilityId,
            GitLabSecurityInspectCapability.CapabilityId
        };

        builder
            .AddCategory(new TaskCategoryDescriptor
            {
                Id = "software.version-control.gitlab",
                Name = "Version Control — GitLab",
                Description =
                    "GitLab platform integration built on the core VCS plugin: authentication verification, project administration, " +
                    "protected branches, members and mirroring, merge request lifecycle, CI/CD pipeline inspection, lint and control, " +
                    "issues, releases and security inspection.",
                Parent = "software.version-control",
                Tags = ["vcs", "gitlab", "merge-request", "review", "ci-cd", "pipeline", "issues", "releases", "security", "protected-branches"],
                Capabilities = capabilityIds,
                Skills = skills.Select(skill => skill.Id).ToList(),
                Examples =
                [
                    "Implement this feature, prepare it for review and publish it to GitLab",
                    "Create a merge request and inspect pipeline status",
                    "Debug a failed GitLab CI pipeline",
                    "Protect the main branch and review project members",
                    "Publish a GitLab release"
                ]
            })
            .AddCapability<GitLabAuthStatusCapability>()
            .AddCapability<GitLabProjectInspectCapability>()
            .AddCapability<GitLabProjectManageCapability>()
            .AddCapability<GitLabMergeRequestCreateCapability>()
            .AddCapability<GitLabMergeRequestInspectCapability>()
            .AddCapability<GitLabMergeRequestReviewCapability>()
            .AddCapability<GitLabMergeRequestUpdateCapability>()
            .AddCapability<GitLabMergeRequestMergeCapability>()
            .AddCapability<GitLabPipelineInspectCapability>()
            .AddCapability<GitLabPipelineManageCapability>()
            .AddCapability<GitLabIssueManageCapability>()
            .AddCapability<GitLabReleaseManageCapability>()
            .AddCapability<GitLabSecurityInspectCapability>();

        foreach (var skill in skills)
        {
            builder.AddSkill(skill);
        }
    }
}
