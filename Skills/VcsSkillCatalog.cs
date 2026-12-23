using System.Reflection;
using System.Text;
using AIO.Sdk.Skills;

namespace AioMcp.Plugins.VcsIntelligence.Skills;

/// <summary>
/// Single source of truth for the core VCS knowledge skills and procedures. Each entry keeps
/// discovery metadata in code and detailed guidance in an embedded Markdown resource so skills
/// can be loaded progressively and independently.
/// </summary>
internal sealed partial class VcsSkillCatalog
{
    private const string ResourcePrefix = "AioMcp.Plugins.VcsIntelligence.Skills.Content.";
    private const string SkillVersion = "1.0.0";

    private const string RepoInspect = "vcs.repository.inspect";
    private const string Status = "vcs.status.inspect";
    private const string Branch = "vcs.branch.manage";
    private const string Diff = "vcs.diff.inspect";
    private const string Review = "vcs.changes.review";
    private const string CommitValidate = "vcs.commit.validate";
    private const string CommitCreate = "vcs.commit.create";
    private const string Remote = "vcs.remote.manage";
    private const string Sync = "vcs.sync";
    private const string Integrate = "vcs.integrate";
    private const string ConflictInspect = "vcs.conflicts.inspect";
    private const string ConflictResolve = "vcs.conflicts.resolve";
    private const string History = "vcs.history.inspect";
    private const string Tag = "vcs.tag.manage";
    private const string Stash = "vcs.stash.manage";
    private const string Ignore = "vcs.ignore.manage";
    private const string StartFeature = "vcs.workflow.start-feature";

    private static readonly string[] CoreRead = [RepoInspect, Status, History];
    private static readonly string[] ReviewCaps = [Status, Diff, Review];

    private static readonly IReadOnlyList<VcsSkillDefinition> Definitions =
    [
        Define("vcs-engineering", "Version Control Engineering Playbook",
            "Entry point for professional version-control work. Routes tasks such as feature development, commits, review, synchronisation, conflict resolution and releases to focused skills and procedures, and explains the opinionated defaults and safety rules.",
            ["vcs", "git", "engineering", "workflow", "routing"],
            ["Implement a feature, prepare it for review and publish it", "Decide which VCS skills and procedures apply to a task", "Understand why a VCS capability refused an operation"],
            ["Inspect repository state before acting and follow existing repository conventions over generic defaults.", "Use deterministic capabilities for repository operations and load focused skills or procedures only when relevant.", "Never commit directly to protected or primary branches; use an isolated feature branch unless the user explicitly chooses otherwise."],
            ["No prior VCS skill is required; load this skill first to route to the right focused skill."],
            [], [RepoInspect, Status, Branch, Diff, Review, CommitValidate, CommitCreate, Sync], []),

        Define("vcs-git-fundamentals", "Git Fundamentals and Repository Management",
            "Core Git mental model and everyday repository operations: discovering the repository, reading status and history, understanding branches, the index, the working tree, remotes and upstream tracking, and interpreting structured capability results safely.",
            ["vcs", "git", "fundamentals"],
            ["Inspect a repository and explain its state", "Understand staged versus unstaged changes and upstream tracking"],
            ["Treat the index as the commit boundary: review staged content before committing.", "Prefer structured vcs capabilities over raw git commands; fall back to git only when no capability covers the operation.", "Verify repository state after every significant operation."],
            ["Know the project root; call vcs.repository.inspect when the repository layout is unknown."],
            [], CoreRead, []),

        Define("vcs-branching-strategies", "Branching Strategies and Branch Management",
            "Branching strategy guidance for Git: short-lived feature branches, trunk-based development, GitHub flow, Git flow variants, branch naming, base-branch selection and protected branches, mapped to safe branch capability operations.",
            ["vcs", "git", "branching", "strategy"],
            ["Choose a branching strategy for a team or repository", "Create, switch, rename or delete a branch safely"],
            ["Prefer short-lived branches from the repository's primary branch and keep them focused on one task.", "Follow existing branch naming and protection conventions detected in the repository.", "Never delete unmerged branches without explicit user approval."],
            ["Load vcs-git-fundamentals first; inspect repository conventions and existing branches."],
            [], [RepoInspect, Status, Branch, StartFeature], ["vcs-git-fundamentals"]),

        Define("vcs-feature-workflow", "Feature Branch Workflow",
            "End-to-end feature development discipline: start from a clean base, create an isolated feature branch, make small reviewable changes, commit atomically, review before committing, synchronise safely and prepare for integration.",
            ["vcs", "git", "feature", "workflow"],
            ["Start a feature branch and implement a change", "Keep a feature branch current without losing work"],
            ["Keep one branch per independent task and avoid mixing unrelated refactors.", "Commit small, coherent units and verify the working tree after each step.", "Coordinate implementation with CodeIntelligence and use VCS capabilities for repository operations."],
            ["Check repository state with vcs.repository.inspect and vcs.status.inspect; load vcs-atomic-commits before committing."],
            [], [StartFeature, Branch, Status, Diff, Review, CommitCreate, Sync], ["vcs-branching-strategies", "vcs-atomic-commits"]),

        Define("vcs-commit-messages", "Commit Message Conventions",
            "Writing and validating clear commit messages: imperative concise subjects, blank line before body, wrapped explanatory body, trailers, Conventional Commits types and scopes, breaking-change markers and respecting repository-specific style.",
            ["vcs", "git", "commit", "message", "conventions"],
            ["Write a commit message for a change", "Validate whether a message follows Conventional Commits"],
            ["Infer the repository style from recent commits and configuration before enforcing a convention.", "Explain what changed and why; use the body for context and trailers for references.", "Validate with vcs.commit.validate and fix errors before committing."],
            ["Load vcs-atomic-commits to decide what belongs in the commit."],
            [], [RepoInspect, CommitValidate, CommitCreate], []),

        Define("vcs-atomic-commits", "Atomic Commits and Staging",
            "Deciding atomic commit boundaries and staging only relevant changes: separate unrelated work, avoid mixing refactors with behaviour changes, review staged diffs, avoid staging generated files or secrets, and verify the commit result.",
            ["vcs", "git", "commit", "atomic", "staging"],
            ["Split a large working-tree change into focused commits", "Decide which files belong in the next commit"],
            ["Each commit should build, pass relevant tests and represent one logical change.", "Prefer explicit paths over stage_all when unrelated or untracked files exist.", "Inspect staged changes with vcs.diff.inspect scope=staged before committing."],
            ["Inspect status and diff first; load vcs-commit-messages before writing the message."],
            [], [Status, Diff, Review, CommitCreate], ["vcs-commit-messages"]),

        Define("vcs-review-changes", "Reviewing Changes Before Committing",
            "Structured self-review and peer-review preparation: inspect working-tree, staged and branch diffs, check for secrets, generated artefacts, conflict markers, unintended files, missing tests and oversized changes, and use CodeIntelligence for language analysis rather than re-implementing it.",
            ["vcs", "git", "review", "diff", "quality"],
            ["Review staged changes before committing", "Prepare a branch diff for pull request review"],
            ["Review the exact diff that will be committed or published, not just the file list.", "Resolve high-severity findings such as possible secrets before committing.", "Use vcs.changes.review for deterministic checks and CodeIntelligence diagnostics for language-aware analysis."],
            ["Know the scope under review: working tree, staged index, branch versus base, or a commit."],
            [], ReviewCaps.Concat([History, CommitValidate]).ToArray(), []),

        Define("vcs-pull-request-workflow", "Pull Request and Merge Request Workflows",
            "Vendor-neutral pull/merge request workflow: branch preparation, pushing, opening a reviewable request with context and test evidence, responding to review, keeping checks green, updating from the base branch and merging with the agreed strategy. Vendor-specific operations live in GitHub and GitLab extension skills.",
            ["vcs", "git", "pull-request", "merge-request", "collaboration"],
            ["Prepare a feature branch for a pull request", "Decide what belongs in a PR description and how to merge"],
            ["Keep pull requests small and focused with a clear problem statement, approach, testing and risk notes.", "Link issues and include screenshots or test output where they help reviewers.", "Load the vendor extension skill for platform-specific create, review and merge capabilities."],
            ["Complete vcs-procedure-prepare-review and ensure the branch is pushed and up to date."],
            [], [Status, Diff, Review, Sync, Branch, History], ["vcs-feature-workflow", "vcs-code-review"]),

        Define("vcs-merge-vs-rebase", "Merge versus Rebase",
            "Choosing between merge and rebase for integrating work: shared-history safety, fast-forward versus merge commits, local cleanup rebases, pull strategies, force-with-lease and repository integration policy.",
            ["vcs", "git", "merge", "rebase", "history"],
            ["Decide whether to merge or rebase a branch", "Safely update a feature branch from main"],
            ["Never rewrite commits that others have based work on unless the team explicitly agrees.", "Prefer fast-forward or merge policy consistent with the repository; rebase private branches to keep history linear when appropriate.", "Use vcs.integrate for merge/rebase and vcs.sync with an explicit strategy; force pushes require explicit user approval."],
            ["Check branch topology with vcs.history.inspect and vcs.status.inspect before integrating."],
            [], [Branch, Integrate, Sync, History, Status], []),

        Define("vcs-conflict-resolution", "Merge Conflict Resolution",
            "Understanding and resolving Git merge/rebase conflicts: inspect stages (base, ours, theirs), read conflict markers, preserve intended behaviour from both sides, validate with builds and tests, mark resolved files and continue or abort safely.",
            ["vcs", "git", "conflict", "merge", "rebase"],
            ["Resolve conflicts during a merge, rebase or stash pop", "Understand stage 1/2/3 entries and decide between ours and theirs"],
            ["Understand both sides before editing; never blindly accept one side unless the user or evidence justifies it.", "Remove every conflict marker, build and test the resolved result, then stage resolved files.", "Use vcs.conflicts.inspect and vcs.conflicts.resolve instead of raw git checkout/add commands."],
            ["Identify the in-progress operation with vcs.status.inspect or vcs.conflicts.inspect."],
            [], [ConflictInspect, ConflictResolve, Integrate, Status, Diff, Review], []),

        Define("vcs-release-management", "Release Management",
            "Preparing and publishing releases from Git: choosing a release branch or commit, verifying status and tests, versioning, changelog and release notes, tagging, pushing tags, creating vendor releases and verifying the published result.",
            ["vcs", "git", "release", "versioning", "delivery"],
            ["Prepare a release from main", "Decide version and release notes from history"],
            ["Release from a verified commit on the intended branch with a clean working tree.", "Use annotated or signed tags with meaningful messages and keep changelog and tag consistent.", "Verify the tag, remote state and vendor release after publishing."],
            ["Confirm release policy, version scheme and CI status; load vcs-version-tagging for tag operations."],
            [], [RepoInspect, Status, History, Tag, Sync, Diff], []),

        Define("vcs-version-tagging", "Version Tagging",
            "Creating and managing semantic and calendar version tags: lightweight versus annotated versus signed tags, tag naming, targeting the release commit, listing tag metadata, deleting tags only with approval, and pushing tags safely.",
            ["vcs", "git", "tag", "versioning"],
            ["Create an annotated version tag for a release", "List tags and verify what commit a tag points to"],
            ["Use annotated tags for releases so author, date and message are recorded.", "Tag the exact verified release commit and never reuse or force-move published version tags.", "Push tags deliberately with vcs.sync follow_tags or explicit tag pushes."],
            ["Know the version number and target commit from vcs.history.inspect and release policy."],
            [], [Tag, History, Sync, Status], ["vcs-release-management"]),

        Define("vcs-repository-hygiene", "Repository Hygiene",
            "Keeping repositories clean and sustainable: no build artefacts, caches, binaries, secrets or editor files in history, sensible .gitignore and .gitattributes, remote cleanup, pruning stale branches, checking large files and avoiding accidental commits.",
            ["vcs", "git", "hygiene", "repository", "maintenance"],
            ["Audit a repository for committed artefacts or secrets", "Clean up stale branches and remotes"],
            ["Prevent problems before committing: ignore generated files and review staged content.", "Remove untracked clutter only when certain it is disposable; never delete user work.", "Report history-rewriting cleanup options rather than performing them without explicit approval."],
            ["Inspect repository status, ignore rules and recent history first."],
            [], [RepoInspect, Status, Ignore, Remote, History, Review], []),

        Define("vcs-gitignore", "Git Ignore Management",
            "Designing and maintaining .gitignore rules: build outputs, dependency caches, environment and secret files, OS and editor files, negation patterns, checking whether a path is ignored, and testing patterns safely before committing.",
            ["vcs", "git", "gitignore", "ignore", "hygiene"],
            ["Add ignore patterns for build output and local environment files", "Check which rule ignores a path"],
            ["Prefer specific, documented patterns over broad wildcards that hide source files.", "Keep shared ignore rules in .gitignore and personal overrides in a global or local exclude file.", "Check with vcs.ignore.manage action=check after adding patterns."],
            ["Identify the generated files or paths that should be ignored and confirm they are not needed in version control."],
            [], [Ignore, Status, Review], ["vcs-repository-hygiene"]),

        Define("vcs-collaboration", "Collaborative Development",
            "Working effectively in shared repositories: synchronising early and often, respecting remote history, communicating through commits and review, keeping branches small, handling upstream changes without surprises, and coordinating with other agents and developers.",
            ["vcs", "git", "collaboration", "teamwork"],
            ["Work on a shared branch with other developers", "Understand how to keep a feature branch current without disrupting others"],
            ["Fetch before deciding whether work is behind the remote; avoid surprising rewrites on shared refs.", "Make integration points explicit through commits, pull requests and review comments.", "Coordinate multi-step changes: isolate work on branches and verify after each shared operation."],
            ["Inspect upstream tracking and remote branches with vcs.repository.inspect and vcs.status.inspect."],
            [], [RepoInspect, Status, Branch, Sync, Review, History], []),

        Define("vcs-code-review", "Code Review with Git and CodeIntelligence",
            "Effective code review supported by VCS and CodeIntelligence: reviewing intent and diff scope, reading surrounding symbols and references, checking tests and diagnostics, giving actionable comments and verifying the final reviewed state. CodeIntelligence owns language analysis; VCS owns change context and history.",
            ["vcs", "git", "review", "code-review", "collaboration"],
            ["Review a pull request diff carefully", "Combine diff inspection with symbol context and diagnostics"],
            ["Review behaviour and design first, then style; cite concrete files and lines.", "Request CodeIntelligence capabilities for symbol understanding and language diagnostics instead of guessing.", "Verify findings against the actual diff and avoid blocking on unsubstantiated preferences."],
            ["Load vcs-review-changes and use vcs.changes.review to prepare structured diff context; use CodeIntelligence skills for language specifics."],
            [], [Status, Diff, Review, History, CommitValidate], []),

        Define("vcs-branch-protection", "Branch Protection and Repository Safety",
            "Protecting shared branches and releases: required reviews and checks, disallowing force pushes and deletions on primary branches, CODEOWNERS and signed commits, least-privilege collaborators, and vendor-specific configuration through platform extensions.",
            ["vcs", "git", "branch-protection", "security", "safety"],
            ["Recommend or configure protection for main", "Review whether a repository workflow is safe for shared branches"],
            ["Protect primary branches with required reviews and status checks before enabling automation that relies on them.", "Never bypass protection or force-push protected branches without explicit approval.", "Use vendor extension capabilities (GitHub branch protection, GitLab protected branches) and verify the resulting rules."],
            ["Identify primary branches and hosting platform via vcs.repository.inspect and the vendor extension."],
            [], [RepoInspect, Status, Branch, Review, Diff], []),

        Define("vcs-safety-and-recovery", "Git Safety and Recovery",
            "Recovering from common Git situations without data loss: inspect before acting, use stash for temporary work, recover commits with reflog/history inspection, undo commits safely, restore files, abort merge/rebase and understand when history rewriting needs explicit approval.",
            ["vcs", "git", "recovery", "safety", "stash"],
            ["Recover work after a bad reset, commit or rebase", "Understand what is safe to undo versus what rewrites history"],
            ["Prefer non-destructive recovery (new commits, revert, stash, abort) over history rewriting.", "Inspect status, history and reflog evidence before destructive commands; require explicit confirmation for abort/drop/delete/force operations.", "Never promise recovery of untracked or stashed data that was never recorded in Git."],
            ["Load vcs-procedure-recover-git; inspect repository state and history first."],
            [], [Status, History, Stash, Branch, Integrate, ConflictInspect, Diff], []),

        Procedure("vcs-procedure-start-task", "Procedure: Start a Development Task",
            "Step-by-step procedure to begin a development task safely: inspect repository, verify clean state, choose base branch, create an isolated feature branch and verify it before editing. Load when starting any non-trivial repository change.",
            ["vcs", "git", "procedure"],
            ["Start a new feature or bug-fix task", "Coordinate branch creation with CodeIntelligence implementation"],
            ["Run steps in order and stop if the working tree has unrelated tracked changes.", "Compose vcs.workflow.start-feature; do not re-implement its checks manually."],
            ["Repository must contain the project."],
            [RepoInspect, Status, StartFeature], [Branch, Diff], ["vcs-feature-workflow"]),

        Procedure("vcs-procedure-feature-branch", "Procedure: Create and Manage a Feature Branch",
            "Procedure for creating, switching, naming, renaming and cleaning up feature branches while preserving unrelated work and verifying the active branch.",
            ["vcs", "git", "procedure"],
            ["Create or switch a feature branch from a chosen base", "Rename or delete a merged branch safely"],
            ["Check status before switching or creating; create with a validated name and start point.", "Delete only merged branches unless the user explicitly approves force deletion."],
            ["Repository is a Git working tree with at least one commit."],
            [Status, Branch], [RepoInspect, StartFeature], ["vcs-branching-strategies"]),

        Procedure("vcs-procedure-prepare-review", "Procedure: Prepare Changes for Review",
            "Procedure to prepare a branch for review: verify branch and status, review the branch diff against the base, run deterministic and CodeIntelligence checks, address findings, ensure commits are clean and well-described, and publish through the vendor extension.",
            ["vcs", "git", "procedure"],
            ["Prepare a feature branch for a pull or merge request", "Run a final review before requesting reviewers"],
            ["Review the complete branch diff and each commit; fix high-severity findings.", "Use vendor extension capabilities to create or update the pull/merge request."],
            ["Changes are committed on a feature branch; base branch is known."],
            [Status, Diff, Review], [History, CommitCreate, Sync], ["vcs-review-changes", "vcs-code-review"]),

        Procedure("vcs-procedure-review-changes", "Procedure: Review Staged and Unstaged Changes",
            "Procedure for reviewing working-tree changes: inspect status, inspect the relevant diff, run risk checks and CodeIntelligence diagnostics, fix issues, and re-review before committing.",
            ["vcs", "git", "procedure"],
            ["Review uncommitted changes before committing", "Check a diff for secrets, artefacts and errors"],
            ["Use scope=staged for what will be committed and scope=working or unstaged for the remaining changes.", "Re-run review after fixes until no high-severity finding remains."],
            ["Repository has working-tree or staged changes."],
            [Status, Diff, Review], [History, CommitValidate], ["vcs-code-review"]),

        Procedure("vcs-procedure-create-commit", "Procedure: Create a Commit",
            "Procedure for creating a well-formed atomic commit: confirm branch and status, stage only relevant paths, validate the commit message, create the commit with hooks enabled, verify the new HEAD and report remaining changes.",
            ["vcs", "git", "procedure"],
            ["Commit staged or selected changes", "Fix a commit message rejected by validation"],
            ["Never use stage_all or no_verify without explicit user approval when unrelated or unchecked files exist.", "Verify commit hash and remaining working-tree status from the structured result."],
            ["Changes are ready and identity is configured."],
            [Status, CommitValidate, CommitCreate], [Diff, Review], ["vcs-atomic-commits", "vcs-commit-messages"]),

        Procedure("vcs-procedure-sync-remote", "Procedure: Synchronise with a Remote Branch",
            "Procedure for fetch/pull/push synchronisation: inspect local status, fetch and inspect divergence, choose fast-forward, rebase or merge according to policy, resolve conflicts, push safely and verify tracking state.",
            ["vcs", "git", "procedure"],
            ["Update a feature branch from the remote", "Push local commits safely"],
            ["Default to fetch plus fast-forward-only pull; choose rebase or merge deliberately based on repository policy.", "Require explicit user approval for force-with-lease pushes."],
            ["Remote is configured and credentials are available in the environment or credential helper."],
            [Status, Sync, Remote], [Integrate, History, ConflictInspect], ["vcs-merge-vs-rebase"]),

        Procedure("vcs-procedure-resolve-conflicts", "Procedure: Resolve Merge, Rebase or Stash Conflicts",
            "Procedure for resolving conflicts deterministically: inspect operation and conflicts, examine stages and markers, edit to preserve intended behaviour, build and test, mark files resolved, continue or abort with the right capabilities and verify the final state.",
            ["vcs", "git", "procedure"],
            ["Resolve conflicts during merge or rebase", "Continue or abort after conflict resolution"],
            ["Never mark a file resolved until conflict markers are removed and the result is valid.", "Prefer continuing after verification; abort only with explicit user approval."],
            ["An operation with unresolved conflicts is in progress."],
            [ConflictInspect, ConflictResolve, Integrate, Status], [Diff, Review], ["vcs-conflict-resolution"]),

        Procedure("vcs-procedure-prepare-release", "Procedure: Prepare and Publish a Release",
            "Procedure to prepare a release: verify branch and clean state, review history and tests since the previous tag, update version and changelog, create an annotated or signed tag, push commit and tags, publish the vendor release and verify published artefacts and tags.",
            ["vcs", "git", "procedure"],
            ["Cut a release from main", "Publish and verify release tags"],
            ["Verify the release commit is on the intended branch and all required checks passed before tagging.", "Verify the remote tag and release after publishing."],
            ["Release version, target branch and vendor platform are known."],
            [Status, History, Tag, Sync], [Diff, Review], ["vcs-release-management", "vcs-version-tagging"]),

        Procedure("vcs-procedure-recover-git", "Procedure: Recover from a Common Git Mistake",
            "Procedure for diagnosing and recovering from common Git mistakes: wrong branch, uncommitted work, bad commit, accidental reset, failed rebase or merge. Inspect first, choose the least destructive recovery, verify and avoid rewriting shared history without approval.",
            ["vcs", "git", "procedure"],
            ["Recover a commit after reset --hard", "Undo a bad local commit or leave a broken rebase"],
            ["Inspect reflog and history before rewriting; create a safety branch or stash when uncertain.", "Never run destructive cleanup or force push without explicit user approval."],
            ["Repository state is accessible; note what operation or mistake occurred."],
            [Status, History, Stash, Integrate, ConflictInspect], [Branch, Diff], ["vcs-safety-and-recovery"]),

        Procedure("vcs-procedure-integrate-work", "Procedure: Complete and Integrate Development Work",
            "Procedure to integrate completed work: verify branch and tests, review the branch diff, commit and push, open or update a pull/merge request, address review feedback and checks, merge using the agreed strategy and verify the integrated branch and cleanup.",
            ["vcs", "git", "procedure"],
            ["Finish a feature branch and integrate it", "Merge after review and green checks"],
            ["Ensure review and required checks pass before merging; keep the base branch current using the team's chosen strategy.", "Verify the merge result and branch cleanup after integration."],
            ["Feature branch work is committed, reviewed and pushed to the vendor platform."],
            [Branch, Integrate, Status], [Diff, Review, Sync, ConflictResolve, History], ["vcs-merge-vs-rebase", "vcs-conflict-resolution"])
    ];

    internal static IReadOnlyList<SkillDescriptor> DescribeAll()
    {
        var assembly = typeof(VcsSkillCatalog).Assembly;
        return Definitions.Select(definition => Describe(definition, assembly)).ToList();
    }

    internal static SkillDescriptor Describe(string id)
    {
        var definition = Definitions.FirstOrDefault(item =>
            string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        if (definition is null)
        {
            throw new KeyNotFoundException($"Unknown VCS skill '{id}'.");
        }

        return Describe(definition, typeof(VcsSkillCatalog).Assembly);
    }

    private static SkillDescriptor Describe(VcsSkillDefinition definition, Assembly assembly)
    {
        return new SkillDescriptor
        {
            Id = definition.Id,
            Name = definition.Name,
            Description = definition.Description,
            Instructions = LoadInstructions(definition, assembly),
            Version = SkillVersion,
            Prerequisites = definition.Prerequisites,
            RequiredCapabilities = definition.RequiredCapabilities,
            RecommendedCapabilities = definition.RecommendedCapabilities,
            Categories = definition.Categories,
            FileTypes = [],
            Examples = definition.Examples,
            WorkflowGuidance = definition.WorkflowGuidance,
            Dependencies = definition.Dependencies
        };
    }

    private static string LoadInstructions(VcsSkillDefinition definition, Assembly assembly)
    {
        var resourceName = ResourcePrefix + definition.Id + ".md";
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded skill content '{resourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Trim();
    }

    private static VcsSkillDefinition Define(
        string id,
        string name,
        string description,
        IReadOnlyList<string> categories,
        IReadOnlyList<string> examples,
        IReadOnlyList<string> workflowGuidance,
        IReadOnlyList<string> prerequisites,
        IReadOnlyList<string> requiredCapabilities,
        IReadOnlyList<string> recommendedCapabilities,
        IReadOnlyList<string> dependencies) =>
        new(id, name, description, categories, examples, workflowGuidance, prerequisites, requiredCapabilities, recommendedCapabilities, dependencies);

    private static VcsSkillDefinition Procedure(
        string id,
        string name,
        string description,
        IReadOnlyList<string> categories,
        IReadOnlyList<string> examples,
        IReadOnlyList<string> workflowGuidance,
        IReadOnlyList<string> prerequisites,
        IReadOnlyList<string> requiredCapabilities,
        IReadOnlyList<string> recommendedCapabilities,
        IReadOnlyList<string> dependencies) =>
        new(
            id,
            name,
            description,
            categories.Concat(["procedure"]).ToList(),
            examples,
            workflowGuidance,
            prerequisites,
            requiredCapabilities,
            recommendedCapabilities,
            dependencies);
}

/// <summary>Metadata for one embedded VCS skill or procedure.</summary>
internal sealed record VcsSkillDefinition(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Examples,
    IReadOnlyList<string> WorkflowGuidance,
    IReadOnlyList<string> Prerequisites,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<string> RecommendedCapabilities,
    IReadOnlyList<string> Dependencies);
