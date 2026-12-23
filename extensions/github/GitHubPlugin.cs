namespace AioMcp.Plugins.VcsIntelligence.GitHub;

/// <summary>
/// AIO MCP plugin entry point for the GitHub vendor extension. Depends on aio.vcs-intelligence for core
/// Git operations and registers GitHub-specific capabilities, skills and procedures in the
/// software.version-control.github category.
/// </summary>
public sealed class GitHubPlugin : IAioPlugin
{
    /// <summary>Registers the GitHub category, capabilities and skills.</summary>
    /// <param name="builder">The host plugin builder.</param>
    public void Configure(IPluginBuilder builder)
    {
        var skills = GitHubSkillCatalog.DescribeAll();
        var capabilityIds = new[]
        {
            GitHubAuthStatusCapability.CapabilityId,
            GitHubRepositoryInspectCapability.CapabilityId,
            GitHubRepositoryManageCapability.CapabilityId,
            GitHubPullRequestCreateCapability.CapabilityId,
            GitHubPullRequestInspectCapability.CapabilityId,
            GitHubPullRequestReviewCapability.CapabilityId,
            GitHubPullRequestUpdateCapability.CapabilityId,
            GitHubPullRequestMergeCapability.CapabilityId,
            GitHubActionsInspectCapability.CapabilityId,
            GitHubActionsManageCapability.CapabilityId,
            GitHubPagesInspectCapability.CapabilityId,
            GitHubPagesConfigureCapability.CapabilityId,
            GitHubIssueManageCapability.CapabilityId,
            GitHubReleaseManageCapability.CapabilityId,
            GitHubSecurityInspectCapability.CapabilityId
        };

        builder
            .AddCategory(new TaskCategoryDescriptor
            {
                Id = "software.version-control.github",
                Name = "Version Control — GitHub",
                Description =
                    "GitHub platform integration built on the core VCS plugin: authentication verification, repository administration, " +
                    "branch protection, collaborators and webhooks, pull request lifecycle, GitHub Actions inspection and control, " +
                    "GitHub Pages setup and troubleshooting, issues, releases and security inspection.",
                Parent = "software.version-control",
                Tags = ["vcs", "github", "pull-request", "review", "actions", "pages", "issues", "releases", "security", "branch-protection"],
                Capabilities = capabilityIds,
                Skills = skills.Select(skill => skill.Id).ToList(),
                Examples =
                [
                    "Implement this feature, prepare it for review and publish it to GitHub",
                    "Create a pull request and inspect its checks",
                    "Enable GitHub Pages from the docs folder and verify HTTPS",
                    "Debug a failed GitHub Actions run",
                    "Protect the main branch and review collaborators"
                ]
            })
            .AddCapability<GitHubAuthStatusCapability>()
            .AddCapability<GitHubRepositoryInspectCapability>()
            .AddCapability<GitHubRepositoryManageCapability>()
            .AddCapability<GitHubPullRequestCreateCapability>()
            .AddCapability<GitHubPullRequestInspectCapability>()
            .AddCapability<GitHubPullRequestReviewCapability>()
            .AddCapability<GitHubPullRequestUpdateCapability>()
            .AddCapability<GitHubPullRequestMergeCapability>()
            .AddCapability<GitHubActionsInspectCapability>()
            .AddCapability<GitHubActionsManageCapability>()
            .AddCapability<GitHubPagesInspectCapability>()
            .AddCapability<GitHubPagesConfigureCapability>()
            .AddCapability<GitHubIssueManageCapability>()
            .AddCapability<GitHubReleaseManageCapability>()
            .AddCapability<GitHubSecurityInspectCapability>();

        foreach (var skill in skills)
        {
            builder.AddSkill(skill);
        }
    }
}
