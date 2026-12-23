namespace AioMcp.Plugins.VcsIntelligence.GitHub.Skills;

internal sealed partial class GitHubSkillCatalog
{
    private const string ResourcePrefix = "AioMcp.Plugins.VcsIntelligence.GitHub.Skills.Content.";
    private const string SkillVersion = "1.0.0";

    private static readonly IReadOnlyList<GitHubSkillDefinition> Definitions =
    [
        Define("vcs-github-repositories", "GitHub Repository Management and Protection",
            "Managing GitHub repositories with gh and REST: repository creation and settings, local remote configuration, branch protection rules, collaborators and least-privilege permissions, webhooks, and verifying changes. Load for repository administration, protection or access tasks.",
            ["vcs", "github", "repository", "branch-protection", "collaborators", "webhooks"],
            ["Configure branch protection for main", "Create a private repository and connect origin", "Add a collaborator with write access"],
            ["Inspect repository state with vcs.github.repository.inspect before changing settings.", "Require explicit user approval and confirm=true for removing protection, removing collaborators or deleting webhooks.", "Verify every administrative change with the capability's verification block."],
            ["Load vcs-github-auth prerequisites: GitHub CLI installed and authenticated (gh auth status)."],
            ["vcs.github.auth.status", "vcs.github.repository.inspect", "vcs.github.repository.manage"], ["vcs-branch-protection"]),

        Define("vcs-github-pull-requests", "GitHub Pull Requests",
            "GitHub pull request lifecycle: creating focused PRs with templates, drafts, descriptions, review requests, reviews and comments, updates, labels, merging strategies and verifying checks/reviews/merge state. Load whenever creating, reviewing or merging a GitHub pull request.",
            ["vcs", "github", "pull-request", "review", "merge"],
            ["Open a pull request for the current feature branch", "Inspect checks and reviews on a PR", "Approve, request changes or merge a PR"],
            ["Prepare the branch diff first with vcs.changes.review and keep PRs small and focused.", "Use vcs.github.pull-request.inspect before reviewing or merging; never bypass failing checks or branch protection.", "Merge only with explicit user approval and confirm=true; choose the repository's agreed merge method."],
            ["Branch is pushed to GitHub; gh is authenticated; load vcs-pull-request-workflow."],
            ["vcs.github.pull-request.create", "vcs.github.pull-request.inspect", "vcs.github.pull-request.review", "vcs.github.pull-request.update", "vcs.github.pull-request.merge"], ["vcs-pull-request-workflow", "vcs-code-review"]),

        Define("vcs-github-actions", "GitHub Actions Workflows and Troubleshooting",
            "Authoring and operating GitHub Actions: workflow files under .github/workflows, triggers, jobs, steps, matrix strategies, runners, secrets and variables, permissions, artifacts, caching, reusable workflows and composite actions, and debugging failed runs via Actions inspect/logs capabilities.",
            ["vcs", "github", "actions", "ci-cd", "workflows"],
            ["Explain or fix a failing GitHub Actions run", "Design a workflow with least-privilege permissions and caching", "Dispatch or rerun a workflow"],
            ["Start from the failing run's jobs and failed steps (vcs.github.actions.inspect action=run, then action=logs), then inspect the workflow YAML with CodeIntelligence.", "Grant workflow permissions explicitly and minimally; pin third-party actions to a commit SHA for security.", "Never put secrets in YAML; use repository/environment secrets with OIDC where possible."],
            ["Load vcs-github-actions before creating or changing workflow files; gh authenticated."],
            ["vcs.github.actions.inspect", "vcs.github.actions.manage"], ["vcs-github-procedure-debug-actions"]),

        Define("vcs-github-pages", "GitHub Pages",
            "GitHub Pages setup and operations: repository requirements, enabling Pages, deploying from a branch and folder (/ or /docs) or through a GitHub Actions workflow, static site configuration, custom domains and DNS, HTTPS certificates, build inspection and troubleshooting.",
            ["vcs", "github", "pages", "static-site", "deployment"],
            ["Enable GitHub Pages for a static site or docs folder", "Configure a custom domain and enforce HTTPS", "Troubleshoot a failed Pages build or 404"],
            ["Inspect Pages state first with vcs.github.pages.inspect; use vcs.github.pages.configure for enable/source/custom domain/HTTPS/build requests.", "Prefer GitHub Actions deployment (build_type=workflow) for built static sites; branch deployment for plain static files or /docs.", "Verify the published URL and HTTPS certificate status; explain DNS propagation delays."],
            ["Repository is on GitHub; gh authenticated; repository admin permission for configuration."],
            ["vcs.github.pages.inspect", "vcs.github.pages.configure", "vcs.github.actions.inspect"], ["vcs-github-procedure-setup-pages"]),

        Define("vcs-github-issues-releases-security", "GitHub Issues, Releases, Packages and Security",
            "GitHub platform features beyond pull requests: issues and templates, discussions, releases and release notes, packages, Dependabot alerts, security advisories, secret scanning, webhooks, GitHub Apps and integrations. Load for issue, release or security inspection tasks.",
            ["vcs", "github", "issues", "releases", "packages", "security", "dependabot"],
            ["Create or triage a GitHub issue", "Publish a GitHub release for a tag", "Inspect Dependabot alerts and security settings"],
            ["Use vcs.github.issue.manage, vcs.github.release.manage and vcs.github.security.inspect; verify mutations from structured results.", "Issue templates live in .github/ISSUE_TEMPLATE and workflows for packages use GitHub Container Registry or npm with GITHUB_TOKEN.", "Treat security alerts and secrets as sensitive; never paste secret values in outputs or commits; rotate exposed credentials."],
            ["Repository resolved via Git remotes or repository argument; gh authenticated."],
            ["vcs.github.issue.manage", "vcs.github.release.manage", "vcs.github.security.inspect"], ["vcs-release-management", "vcs-github-repositories"]),

        Procedure("vcs-github-procedure-publish-change", "Procedure: Prepare, Publish and Merge a GitHub Pull Request",
            "End-to-end GitHub procedure: verify local branch and diff, push, create or update the PR with template body, link issues, inspect checks, request review, address feedback, merge with confirmed method and verify merged state.",
            ["vcs", "github", "procedure"],
            ["Take a feature branch from commit to merged PR on GitHub"],
            ["Compose vcs.sync, vendor PR capabilities and vcs.changes.review; inspect before merging and verify after."],
            ["GitHub CLI authenticated; feature branch committed; base branch known."],
            ["vcs.github.pull-request.create", "vcs.github.pull-request.inspect", "vcs.github.pull-request.review", "vcs.github.pull-request.update", "vcs.github.pull-request.merge"], ["vcs-procedure-prepare-review", "vcs-procedure-integrate-work"]),

        Procedure("vcs-github-procedure-setup-pages", "Procedure: Set Up GitHub Pages",
            "Complete GitHub Pages setup: inspect current state, choose branch or workflow source, enable Pages, configure source/custom domain/HTTPS, verify build and published URL, troubleshoot errors.",
            ["vcs", "github", "procedure"],
            ["Enable and verify GitHub Pages for a repository"],
            ["Inspect before enabling; make one configuration change at a time and verify after each; explain asynchronous DNS/TLS steps."],
            ["Repository on GitHub; gh authenticated; repository admin permission."],
            ["vcs.github.pages.inspect", "vcs.github.pages.configure"], ["vcs-github-pages", "vcs-github-actions"]),

        Procedure("vcs-github-procedure-debug-actions", "Procedure: Debug a Failed GitHub Actions Run",
            "Procedure for diagnosing failed GitHub Actions runs: find the run, inspect failed jobs and steps, read bounded logs, reproduce locally, fix workflow or source with CodeIntelligence, push and rerun, then verify success.",
            ["vcs", "github", "procedure"],
            ["Investigate and fix a red CI run on GitHub"],
            ["Evidence first: inspect jobs/steps and logs before editing.", "Rerun only after pushing a fix or confirming flakiness; never disable checks to hide failures."],
            ["Run id known or discoverable via vcs.github.actions.inspect action=runs."],
            ["vcs.github.actions.inspect", "vcs.github.actions.manage"], ["vcs-github-actions"]),

        Procedure("vcs-github-procedure-protect-branch", "Procedure: Protect a GitHub Branch",
            "Procedure for configuring GitHub branch protection: inspect repository and existing rules, agree requirements, apply protection with required checks and reviews, verify, and advise on safe exceptions.",
            ["vcs", "github", "procedure"],
            ["Protect main with required reviews, checks and no force pushes"],
            ["Identify required status-check names from CI runs before configuring.", "Apply protection, verify the returned state, and never remove protection without explicit approval and confirm=true."],
            ["Repository admin permission; gh authenticated."],
            ["vcs.github.repository.inspect", "vcs.github.repository.manage"], ["vcs-github-repositories", "vcs-branch-protection"])
    ];

    internal static IReadOnlyList<SkillDescriptor> DescribeAll()
    {
        var assembly = typeof(GitHubSkillCatalog).Assembly;
        return Definitions.Select(definition => Describe(definition, assembly)).ToList();
    }

    private static SkillDescriptor Describe(GitHubSkillDefinition definition, System.Reflection.Assembly assembly)
    {
        var resourceName = ResourcePrefix + definition.Id + ".md";
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded skill content '{resourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return new SkillDescriptor
        {
            Id = definition.Id,
            Name = definition.Name,
            Description = definition.Description,
            Instructions = reader.ReadToEnd().Trim(),
            Version = SkillVersion,
            Prerequisites = definition.Prerequisites,
            RequiredCapabilities = definition.RequiredCapabilities,
            RecommendedCapabilities = definition.RequiredCapabilities,
            Categories = definition.Categories,
            FileTypes = [],
            Examples = definition.Examples,
            WorkflowGuidance = definition.WorkflowGuidance,
            Dependencies = definition.Dependencies
        };
    }

    private static GitHubSkillDefinition Define(string id, string name, string description, IReadOnlyList<string> categories, IReadOnlyList<string> examples, IReadOnlyList<string> workflowGuidance, IReadOnlyList<string> prerequisites, IReadOnlyList<string> requiredCapabilities, IReadOnlyList<string> dependencies) =>
        new(id, name, description, categories, examples, workflowGuidance, prerequisites, requiredCapabilities, dependencies);

    private static GitHubSkillDefinition Procedure(string id, string name, string description, IReadOnlyList<string> categories, IReadOnlyList<string> examples, IReadOnlyList<string> workflowGuidance, IReadOnlyList<string> prerequisites, IReadOnlyList<string> requiredCapabilities, IReadOnlyList<string> dependencies) =>
        new(id, name, description, categories.Concat(["procedure"]).ToList(), examples, workflowGuidance, prerequisites, requiredCapabilities, dependencies);
}

internal sealed record GitHubSkillDefinition(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Examples,
    IReadOnlyList<string> WorkflowGuidance,
    IReadOnlyList<string> Prerequisites,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<string> Dependencies);
