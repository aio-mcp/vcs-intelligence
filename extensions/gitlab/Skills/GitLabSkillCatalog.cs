namespace AioMcp.Plugins.VcsIntelligence.GitLab.Skills;

internal sealed partial class GitLabSkillCatalog
{
    private const string ResourcePrefix = "AioMcp.Plugins.VcsIntelligence.GitLab.Skills.Content.";
    private const string SkillVersion = "1.0.0";

    private static readonly IReadOnlyList<GitLabSkillDefinition> Definitions =
    [
        Define("vcs-gitlab-projects", "GitLab Project Management and Protection",
            "Managing GitLab projects: creation and settings, local remote configuration, protected branches, members and access levels, repository mirroring (pull/push), groups/subgroups context and verification. Load for GitLab project administration or protection tasks.",
            ["vcs", "gitlab", "project", "protected-branches", "members", "mirroring"],
            ["Protect the default branch on GitLab", "Create a private GitLab project and configure origin", "Add a developer to a project"],
            ["Inspect with vcs.gitlab.project.inspect before changing settings.", "Use least-privilege access levels (Guest/Reporter/Developer/Maintainer/Owner) and confirm=true for unprotect-branch or remove-member.", "Verify every administrative change from the returned verification block."],
            ["glab installed and authenticated (vcs.gitlab.auth.status); maintainer/owner permission for admin actions."],
            ["vcs.gitlab.project.inspect", "vcs.gitlab.project.manage"], ["vcs-branch-protection"]),

        Define("vcs-gitlab-merge-requests", "GitLab Merge Requests",
            "GitLab merge request lifecycle: creating with templates and draft prefix, inspecting approvals/pipelines/discussions/changes, approving, commenting, updating, draft/ready, labels, close/reopen, merging with squash/source-branch removal and optional auto-merge when pipeline succeeds.",
            ["vcs", "gitlab", "merge-request", "review", "merge"],
            ["Create a merge request for the current branch", "Check approvals and pipeline before merging", "Approve or comment on a merge request"],
            ["Prepare and review the branch diff before opening the MR; keep MRs small and focused.", "Inspect approvals, pipeline and unresolved discussions before merging; never bypass protections.", "Merge only with explicit user approval and confirm=true."],
            ["Feature branch pushed to GitLab; glab authenticated; load vcs-pull-request-workflow."],
            ["vcs.gitlab.merge-request.create", "vcs.gitlab.merge-request.inspect", "vcs.gitlab.merge-request.review", "vcs.gitlab.merge-request.update", "vcs.gitlab.merge-request.merge"], ["vcs-pull-request-workflow", "vcs-code-review"]),

        Define("vcs-gitlab-ci-cd", "GitLab CI/CD Configuration and Pipelines",
            "Designing and operating .gitlab-ci.yml: stages, jobs, script/before_script/after_script, rules, needs/DAG, extends and hidden templates, includes and components, runners/tags, variables and protected/masked secrets, environments and deployments, artifacts, cache, services, workflow rules and pipeline troubleshooting.",
            ["vcs", "gitlab", "ci-cd", "pipeline", "gitlab-ci"],
            ["Diagnose a failing GitLab pipeline", "Write a .gitlab-ci.yml with stages, caching and rules", "Lint and run a pipeline"],
            ["Structure pipelines with clear stages and explicit rules; prefer needs for faster DAG execution and workflow:rules to avoid duplicate pipelines.", "Use protected/masked variables or external secret managers; never hard-code secrets. Use artifacts/cache deliberately with expiry.", "Lint changes with vcs.gitlab.pipeline.inspect action=lint and inspect jobs/logs before/after retrying."],
            ["glab authenticated; project CI config known; load vcs-gitlab-ci-cd before editing .gitlab-ci.yml."],
            ["vcs.gitlab.pipeline.inspect", "vcs.gitlab.pipeline.manage"], ["vcs-gitlab-procedure-debug-pipeline", "vcs-gitlab-procedure-setup-ci"]),

        Define("vcs-gitlab-issues-releases", "GitLab Issues, Milestones, Releases, Registries and Wikis",
            "GitLab collaboration features beyond merge requests: issues and labels, issue boards, milestones, releases and release notes, container registry, package registry, project wikis, webhooks and integrations. Load for issue, milestone or release work.",
            ["vcs", "gitlab", "issues", "milestones", "releases", "packages", "wiki", "webhooks"],
            ["Create an issue with labels and milestone", "Publish a GitLab release from a tag", "Document registry and wiki conventions"],
            ["Use vcs.gitlab.issue.manage and vcs.gitlab.release.manage; verify mutations from results.", "Release from a verified tag created with vcs.tag.manage; generate notes describing user impact and breaking changes.", "Describe boards, registries, wikis, webhooks and integrations with concrete glab/API guidance; never expose registry or webhook secrets."],
            ["glab authenticated; project resolved from Git remotes or project argument."],
            ["vcs.gitlab.issue.manage", "vcs.gitlab.release.manage"], ["vcs-release-management"]),

        Define("vcs-gitlab-security", "GitLab Security Scanning and Vulnerability Management",
            "GitLab security features: SAST, Secret Detection, Dependency Scanning, Container Scanning, DAST, license scanning; scanner templates in .gitlab-ci.yml; vulnerability findings triage; security advisories; protected variables and secret rotation. Load for security scanning or vulnerability tasks.",
            ["vcs", "gitlab", "security", "vulnerabilities", "sast", "secret-detection"],
            ["Enable SAST and secret detection in GitLab CI", "Inspect and triage vulnerabilities", "Rotate a leaked secret safely"],
            ["Configure scanners through official GitLab CI templates/components or the Security Configuration UI; keep scanner versions current.", "Inspect findings with vcs.gitlab.security.inspect; triage and fix or explicitly document dismissal with user acceptance.", "For leaked secrets: revoke/rotate first, then remove from repository content; never paste secrets into issues or commits."],
            ["glab authenticated; tier limitations may apply for vulnerability APIs/dashboards."],
            ["vcs.gitlab.security.inspect"], ["vcs-gitlab-ci-cd", "vcs-gitlab-issues-releases"]),

        Procedure("vcs-gitlab-procedure-publish-change", "Procedure: Prepare, Publish and Merge a GitLab Merge Request",
            "End-to-end GitLab procedure: verify branch and diff, push, create/update MR with template and draft state, inspect pipeline/approvals/discussions, address feedback, keep branch current, merge with explicit approval and verify merged state and cleanup.",
            ["vcs", "gitlab", "procedure"],
            ["Take a feature branch to a merged GitLab merge request"],
            ["Compose vcs.sync, vcs.gitlab.merge-request.* and vcs.changes.review; inspect approvals/pipelines before merge and verify after."],
            ["glab authenticated; feature branch committed and pushed; target branch known."],
            ["vcs.gitlab.merge-request.create", "vcs.gitlab.merge-request.inspect", "vcs.gitlab.merge-request.review", "vcs.gitlab.merge-request.update", "vcs.gitlab.merge-request.merge", "vcs.gitlab.pipeline.inspect"], ["vcs-procedure-prepare-review", "vcs-procedure-integrate-work"]),

        Procedure("vcs-gitlab-procedure-debug-pipeline", "Procedure: Debug a Failed GitLab Pipeline",
            "Procedure for diagnosing failing GitLab CI pipelines: inspect latest pipeline/jobs, read failed job traces, inspect .gitlab-ci.yml and source with CodeIntelligence, fix, lint, commit and push, run or retry pipeline, verify success.",
            ["vcs", "gitlab", "procedure"],
            ["Investigate and fix a red pipeline on GitLab"],
            ["Read job list and failure_reason/logs before editing; change configuration deliberately and verify with lint.", "Rerun only after pushing fixes or confirming flakiness; never disable required jobs to hide failures."],
            ["Pipeline id known or discoverable with action=status; glab authenticated."],
            ["vcs.gitlab.pipeline.inspect", "vcs.gitlab.pipeline.manage"], ["vcs-gitlab-ci-cd"]),

        Procedure("vcs-gitlab-procedure-setup-ci", "Procedure: Configure .gitlab-ci.yml for a Project",
            "Procedure to author or modernize GitLab CI: understand project toolchain, define stages/jobs/rules/needs, add caching/artifacts and secrets guidance, validate with CI lint, run pipeline and verify status.",
            ["vcs", "gitlab", "procedure"],
            ["Create a .gitlab-ci.yml for a new project", "Add rules, cache and artifacts to an existing pipeline"],
            ["Use CodeIntelligence to inspect project build/test commands; keep pipelines minimal and fast first, then optimise.", "Lint with vcs.gitlab.pipeline.inspect action=lint before committing; run and verify with pipeline inspect."],
            ["Project toolchain and test commands known."],
            ["vcs.gitlab.pipeline.inspect", "vcs.gitlab.pipeline.manage"], ["vcs-gitlab-ci-cd", "vcs-procedure-create-commit"]),

        Procedure("vcs-gitlab-procedure-protect-project", "Procedure: Protect a GitLab Project and Branches",
            "Procedure for hardening GitLab repositories: inspect settings and members, configure merge settings and protected branches, apply least-privilege members, verify, and advise on safe exceptions/removal approvals.",
            ["vcs", "gitlab", "procedure"],
            ["Protect main and require pipeline/approvals on GitLab", "Review project members and mirroring"],
            ["Agree protection and merge settings with the user before applying; verify each change; remove protections/members only with confirm=true after explicit approval."],
            ["Maintainer/owner permission; glab authenticated."],
            ["vcs.gitlab.project.inspect", "vcs.gitlab.project.manage"], ["vcs-gitlab-projects", "vcs-branch-protection"])
    ];

    internal static IReadOnlyList<SkillDescriptor> DescribeAll()
    {
        var assembly = typeof(GitLabSkillCatalog).Assembly;
        return Definitions.Select(definition => Describe(definition, assembly)).ToList();
    }

    private static SkillDescriptor Describe(GitLabSkillDefinition definition, System.Reflection.Assembly assembly)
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

    private static GitLabSkillDefinition Define(string id, string name, string description, IReadOnlyList<string> categories, IReadOnlyList<string> examples, IReadOnlyList<string> workflowGuidance, IReadOnlyList<string> prerequisites, IReadOnlyList<string> requiredCapabilities, IReadOnlyList<string> dependencies) =>
        new(id, name, description, categories, examples, workflowGuidance, prerequisites, requiredCapabilities, dependencies);

    private static GitLabSkillDefinition Procedure(string id, string name, string description, IReadOnlyList<string> categories, IReadOnlyList<string> examples, IReadOnlyList<string> workflowGuidance, IReadOnlyList<string> prerequisites, IReadOnlyList<string> requiredCapabilities, IReadOnlyList<string> dependencies) =>
        new(id, name, description, categories.Concat(["procedure"]).ToList(), examples, workflowGuidance, prerequisites, requiredCapabilities, dependencies);
}

internal sealed record GitLabSkillDefinition(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Examples,
    IReadOnlyList<string> WorkflowGuidance,
    IReadOnlyList<string> Prerequisites,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<string> Dependencies);
