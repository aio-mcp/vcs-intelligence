# AIO VCS Intelligence

Professional version-control intelligence for [AIO MCP](https://aio-mcp.github.io/core/): deterministic Git capabilities, opinionated engineering skills, reusable procedures, and composable vendor extensions for GitHub and GitLab.

The goal is not to wrap raw Git commands. It is to give an LLM the knowledge and tools to manage repositories, follow established engineering practices, collaborate effectively and use the wider functionality of VCS platforms — while leaving code analysis and source changes to [AIO Code Intelligence](https://aio-mcp.github.io/code-intelligence/).

## Plugins

This repository builds three composable AIO MCP plugins:

| Plugin | Project | Purpose |
|---|---|---|
| `aio.vcs-intelligence` | root project | Core version control: Git repository operations, review preparation, skills, procedures and repository context provider. |
| `aio.vcs-intelligence.github` | `extensions/github` | GitHub extension: repository administration, branch protection, collaborators, webhooks, pull requests, Actions, Pages, issues, releases and security inspection. |
| `aio.vcs-intelligence.gitlab` | `extensions/gitlab` | GitLab extension: project management, protected branches, members, mirroring, merge requests, CI/CD pipelines and lint, issues, releases and security inspection. |

The extensions declare a required dependency on `aio.vcs-intelligence` in their `aio.plugin.json` and compose its capabilities at runtime (for example `vcs.repository.inspect`, `vcs.status.inspect`, `vcs.remote.manage`) rather than duplicating repository handling. A new provider (Bitbucket, Azure DevOps, Gitea, ...) is added as a new plugin project under `extensions/<provider>/` with its own manifest depending on the core plugin; the core VCS implementation does not change.

```
aio.vcs-intelligence (core, C#/.NET 10)
  ├── deterministic Git capabilities (17)
  ├── engineering skills (18) + procedures (10), embedded Markdown
  ├── vcs.repository.context context provider
  └── optional dependency: aio.code-intelligence
        ▲                                   ▲
        │ requires                          │ requires
aio.vcs-intelligence.github          aio.vcs-intelligence.gitlab
  ├── 15 gh/API capabilities           ├── 13 glab/API capabilities
  ├── 5 skills + 4 procedures          ├── 5 skills + 4 procedures
  └── category software.version-control.github   └── category software.version-control.gitlab
```

## Requirements

- .NET 10 SDK for building and testing.
- Git 2.30+ on `PATH` for core capabilities (`VCS_GIT_EXECUTABLE` overrides the executable path).
- GitHub CLI (`gh`) installed and authenticated (`gh auth login`, or `GH_TOKEN`/`GITHUB_TOKEN`) for GitHub capabilities (`VCS_GH_EXECUTABLE` overrides the binary).
- GitLab CLI (`glab`) installed and authenticated (`glab auth login`, or `GITLAB_TOKEN`/`GL_TOKEN`) for GitLab capabilities (`VCS_GLAB_EXECUTABLE` overrides the binary; `VCS_GITLAB_HOST` sets a self-managed host, default `gitlab.com`).
- AIO MCP CLI/runtime 0.0.8+ for installation; plugins reference `AIO.Sdk` 0.0.6.

## Build, test and install

```bash
dotnet build VcsIntelligence.slnx -c Release
dotnet test VcsIntelligence.slnx -c Release
```

Install the core plugin and any extensions you need into your AIO MCP home (grant permissions and trust the plugin skills so they can be loaded):

```bash
aio-mcp install ./bin/Release/net10.0 --grant --trust
aio-mcp install ./extensions/github/bin/Release/net10.0 --grant --trust
aio-mcp install ./extensions/gitlab/bin/Release/net10.0 --grant --trust
```

For local development without installing:

```bash
aio-mcp --this list-actions --tag vcs
aio-mcp --this call-capability vcs.repository.inspect '{}'
```

To test the complete suite (core + both extensions) against an isolated AIO home:

```bash
HOME_DIR=/tmp/aiomcp-vcs-home
aio-mcp install ./bin/Release/net10.0 --home "$HOME_DIR" --grant --trust
aio-mcp install ./extensions/github/bin/Release/net10.0 --home "$HOME_DIR" --grant --trust
aio-mcp install ./extensions/gitlab/bin/Release/net10.0 --home "$HOME_DIR" --grant --trust
aio-mcp --this list-actions --home "$HOME_DIR" --tag vcs --project /path/to/a/git/repo
```

## Core capabilities (`aio.vcs-intelligence`)

All capabilities take repository paths relative to the project root (absolute paths inside the repository are also accepted), reject option-like ref names and paths outside the repository, run Git non-interactively (no editors/pagers/prompts) and return structured JSON with a `verification` section where applicable.

| Capability | Kind | Purpose |
|---|---|---|
| `vcs.repository.inspect` | read | Repository discovery, current commit, remotes, relevant config, in-progress operations, inferred commit-message conventions and default branch. |
| `vcs.status.inspect` | read | Branch, upstream ahead/behind, staged/unstaged/untracked/conflicted files, operations in progress. |
| `vcs.branch.manage` | write | `list`, `create` (optional start point, switch), `switch`, `delete` (safe unless `force=true` + `confirm=true`), `rename`. |
| `vcs.diff.inspect` | read | Scopes `working`, `staged`, `unstaged`, `branch`, `commit`, `range`; changed-file status/numstat plus size-bounded patch. |
| `vcs.changes.review` | read | Diff context for review + deterministic risk findings (possible secrets, sensitive files, generated artefacts, conflict markers, large changes) + optional CodeIntelligence language diagnostics. |
| `vcs.commit.validate` | read | Structural and Conventional Commits validation with errors/warnings and parsed type/scope/breaking fields. |
| `vcs.commit.create` | write | Optional explicit `paths` or `stage_all`, message validation, identity check, hooks on by default (`no_verify` only explicitly), post-commit verification of new HEAD and remaining status. |
| `vcs.remote.manage` | write | `list`, `add`, `set-url`, `rename`, `remove` (`confirm=true` required). No network access. |
| `vcs.sync` | write + network | `fetch` (prune + update summary), `pull` (`ff-only` default, or `rebase`/`merge`; structured conflict state), `push` (`--set-upstream`, `follow_tags`; `--force-with-lease` only with `force_with_lease=true` + `confirm=true`). |
| `vcs.integrate` | write | `merge` (optional `--no-ff`, message), `rebase`, `continue`, `abort`/`skip` (`confirm=true`), structured conflict state instead of raw errors. |
| `vcs.conflicts.inspect` | read | Conflict paths, index stages 1/2/3 (base/ours/theirs), marker counts, operation state and next steps. |
| `vcs.conflicts.resolve` | write | `stage` resolved paths, or `take_ours`/`take_theirs` (`confirm=true`), returns remaining conflicts and verification. |
| `vcs.history.inspect` | read | `log` (limit/ref/path filters, structured commits) and `show` (metadata, files, stats, optional bounded patch). |
| `vcs.tag.manage` | write | `list` (lightweight/annotated metadata), `create` (lightweight, annotated, signed with message), `delete` (`confirm=true`). Local tags only; push with `vcs.sync follow_tags`. |
| `vcs.stash.manage` | write | `list`, `push` (message, include untracked), `pop`/`apply` (structured conflict state), `drop` (`confirm=true`). |
| `vcs.ignore.manage` | write | `.gitignore` `list`, `add` (deduplicated, newline-safe), `remove`, `check` via `git check-ignore -v --no-index`. |
| `vcs.workflow.start-feature` | composite | Composes `vcs.repository.inspect` → `vcs.status.inspect` → `vcs.branch.manage create`; blocks dirty tracked trees, allows untracked with warning, verifies branch checkout. |

The **`vcs.repository.context` context provider** contributes `{ type: "git", branch, detached, head, upstream, ahead, behind, clean, staged, unstaged, untracked, conflicts, operationsInProgress, remotes }` to AIO project context.

### Core skills and procedures

Knowledge skills: `vcs-engineering` (routing playbook), `vcs-git-fundamentals`, `vcs-branching-strategies`, `vcs-feature-workflow`, `vcs-commit-messages`, `vcs-atomic-commits`, `vcs-review-changes`, `vcs-pull-request-workflow`, `vcs-merge-vs-rebase`, `vcs-conflict-resolution`, `vcs-release-management`, `vcs-version-tagging`, `vcs-repository-hygiene`, `vcs-gitignore`, `vcs-collaboration`, `vcs-code-review`, `vcs-branch-protection`, `vcs-safety-and-recovery`.

Procedures (registered as skills with the `procedure` category so they are discoverable, with prerequisites, composed capabilities, expected outcome, verification and limitations): `vcs-procedure-start-task`, `vcs-procedure-feature-branch`, `vcs-procedure-prepare-review`, `vcs-procedure-review-changes`, `vcs-procedure-create-commit`, `vcs-procedure-sync-remote`, `vcs-procedure-resolve-conflicts`, `vcs-procedure-prepare-release`, `vcs-procedure-recover-git`, `vcs-procedure-integrate-work`.

Skill content lives in `Skills/Content/<skill-id>.md` and is embedded per file; the catalog in `Skills/VcsSkillCatalog.cs` holds only lightweight metadata and loads each skill independently.

## GitHub extension (`aio.vcs-intelligence.github`)

| Capability | Kind | Highlights |
|---|---|---|
| `vcs.github.auth.status` | read | `gh` availability, auth status, version, remediation steps. |
| `vcs.github.repository.inspect` | read | Repository metadata/settings, branches, default-branch protection, collaborators and webhooks (permission-limited sections reported unavailable). |
| `vcs.github.repository.manage` | admin/write | `create`, `edit` settings, `configure-remote` (composes `vcs.remote.manage`), `set-branch-protection`, `remove-branch-protection`*, `add-collaborator`, `remove-collaborator`*, `create-webhook`, `delete-webhook`*. |
| `vcs.github.pull-request.create` | write | Title/head/base inference, repository PR template fallback, draft support, verification. |
| `vcs.github.pull-request.inspect` | read | PR metadata/mergeability, files/patches, reviews, check runs and summary counts. |
| `vcs.github.pull-request.review` | write | `approve`, `request-changes`, `comment`, `add-comment` (general or inline `path`/`line`), `request-reviewers`. |
| `vcs.github.pull-request.update` | write | `edit`, `ready`/`draft` (GraphQL mutations), `add-labels`/`remove-labels`, `close`/`reopen`. |
| `vcs.github.pull-request.merge` | write | *Requires `confirm=true`*; merge/squash/rebase, optional commit title/message, `expected_head_sha`, same-repo branch deletion, verification. |
| `vcs.github.actions.inspect` | read | `workflows`, `runs`, `run` (jobs + failed steps), `logs` (failed-job log, fallback full log, tail-bounded). |
| `vcs.github.actions.manage` | write | `dispatch` (ref/inputs), `rerun` (failed jobs default or all), `cancel`. |
| `vcs.github.pages.inspect` | read | Pages enabled state, build type/source, custom domain, HTTPS certificate, recent builds/errors. |
| `vcs.github.pages.configure` | admin/write | `enable` (branch or workflow build type), `configure-source`, `set-custom-domain`, `enable-https`, `request-build`, `disable`*; every step verified. |
| `vcs.github.issue.manage` | write | `create`, `list`, `view` (with comments), `comment`, `close`, `reopen`, `edit` (title/body/labels/assignees). |
| `vcs.github.release.manage` | write | `list`, `view`, `create` (generated notes option), `edit`, `delete`*. |
| `vcs.github.security.inspect` | read | `dependabot-alerts`, `security-advisories`, `repo-security` (security_and_analysis, Dependabot updates state) with structured unavailable guidance. |

`*` requires explicit user approval and `confirm=true`.

GitHub skills: `vcs-github-repositories`, `vcs-github-pull-requests`, `vcs-github-actions`, `vcs-github-pages`, `vcs-github-issues-releases-security`, plus procedures `vcs-github-procedure-publish-change`, `vcs-github-procedure-setup-pages`, `vcs-github-procedure-debug-actions`, `vcs-github-procedure-protect-branch`. Content lives in `extensions/github/Skills/Content/`.

GitHub requests go through `gh api` with JSON stdin bodies and JSON stdout parsed into structured results. Missing `gh`, authentication failures, permission errors and unavailable features are returned as structured failure/unavailable results with next steps.

## GitLab extension (`aio.vcs-intelligence.gitlab`)

| Capability | Kind | Highlights |
|---|---|---|
| `vcs.gitlab.auth.status` | read | `glab` availability, auth status, version, remediation steps. |
| `vcs.gitlab.project.inspect` | read | Project metadata/settings, protected branches, members, mirroring state. |
| `vcs.gitlab.project.manage` | admin/write | `create`, `edit` settings, `configure-remote` (composes `vcs.remote.manage`), `protect-branch`, `unprotect-branch`*, `add-member` (role → access level), `remove-member`*, `configure-mirror` (`pull` or `push`). |
| `vcs.gitlab.merge-request.create` | write | Source defaults to current branch, target to project default branch, template fallback, draft prefix, verification. |
| `vcs.gitlab.merge-request.inspect` | read | Merge status, approvals, pipelines, discussions summary, changes. |
| `vcs.gitlab.merge-request.review` | write | `approve`, `unapprove`, `comment`; approvals verified. |
| `vcs.gitlab.merge-request.update` | write | `edit`, `ready`/`draft` (title prefix), `add-labels`/`remove-labels`, `close`/`reopen`. |
| `vcs.gitlab.merge-request.merge` | write | *Requires `confirm=true`*; squash, source-branch removal, `auto_merge` (`merge_when_pipeline_succeeds`), `expected_head_sha`; verifies merged state. |
| `vcs.gitlab.pipeline.inspect` | read | `status`, `list`, `jobs` (failure reasons), `log` (bounded job trace), `lint` (CI Lint for `.gitlab-ci.yml` or supplied content). |
| `vcs.gitlab.pipeline.manage` | write | `run` (ref/variables), `retry`/`cancel` by pipeline or job id. |
| `vcs.gitlab.issue.manage` | write | `create`, `list`, `view` (with notes), `comment`, `close`, `reopen`, `edit` (title/description/labels/milestone). |
| `vcs.gitlab.release.manage` | write | `list`, `view`, `create` (optional `ref` creates tag), `update`, `delete`*. |
| `vcs.gitlab.security.inspect` | read | `vulnerabilities` (filters; tier/permission-aware unavailable result), `project-security` (merge safeguards and security-related settings). |

`*` requires explicit user approval and `confirm=true`.

GitLab skills: `vcs-gitlab-projects`, `vcs-gitlab-merge-requests`, `vcs-gitlab-ci-cd`, `vcs-gitlab-issues-releases`, `vcs-gitlab-security`, plus procedures `vcs-gitlab-procedure-publish-change`, `vcs-gitlab-procedure-debug-pipeline`, `vcs-gitlab-procedure-setup-ci`, `vcs-gitlab-procedure-protect-project`. Content lives in `extensions/gitlab/Skills/Content/`.

## CI and NuGet publishing

GitHub Actions workflows live in `.github/workflows/`:

- **`ci.yml`** — on pushes to `main` and pull requests: restore, build Release, run all tests and pack the three NuGet packages (`VcsIntelligence.slnx`).
- **`publish-nuget.yml`** — on a GitHub release being created: derives the package version from the release tag (`v1.2.3` or `1.2.3`, optional prerelease suffix), syncs that version into all three `aio.plugin.json` manifests (`aio.plugin.json`, `extensions/github/aio.plugin.json`, `extensions/gitlab/aio.plugin.json`), builds and packs the solution, requests a short-lived key via NuGet Trusted Publishing (`NuGet/login@v1`), and pushes every `*.nupkg` to nuget.org with `--skip-duplicate`.

### Before the first NuGet publish

The publish workflow uses NuGet Trusted Publishing (OIDC), matching the sibling AIO plugins. Before creating the first release:

1. Add a repository secret named `NUGET_USER` (your nuget.org user name) under **Settings → Secrets and variables → Actions** for `aio-mcp/vcs-intelligence`.
2. Create a NuGet Trusted Publishing policy on nuget.org for the `AioMcp.Plugins.VcsIntelligence`, `AioMcp.Plugins.VcsIntelligence.GitHub` and `AioMcp.Plugins.VcsIntelligence.GitLab` packages, pointing at GitHub repository `aio-mcp/vcs-intelligence` (workflow `publish-nuget.yml`, environment empty). Alternatively configure your nuget.org trusted-publisher account policy as done for the sibling repositories.
3. Create a GitHub release/tag such as `v1.0.0` once the secret and trusted publisher are in place. Creating the release starts the publish workflow; no publish is triggered by a normal push to `main`.

The initial `v1.0.0` release has intentionally not been created yet, so NuGet publishing waits until the secret and trusted-publisher configuration are added.

## Safety, permissions and deterministic behaviour

- **Permissions**: manifest permissions are least-privilege per plugin (`FileSystemRead`, `GitRead`, `ProcessExecution` for core read; `GitWrite`/`FileSystemWrite` for local writes; `NetworkAccess` for remote sync/provider calls). Every capability declares the exact permissions it needs; install with `--grant --trust` (or grant selectively in `~/.aiomcp/config.json`).
- **Agreement gates**: destructive or externally significant actions refuse to proceed without `confirm=true`: force branch deletion, tag deletion, stash drop, remote removal, force-with-lease push, abort/skip of integrations, taking one conflict side, PR/MR merge, removing branch protection, removing collaborators/members, deleting webhooks/releases, disabling GitHub Pages.
- **Safe defaults**: `pull` defaults to `ff-only`; `merge` never uses plain `--force`; force push only `--force-with-lease` and only with confirmation; `vcs.commit.create` runs hooks unless explicitly told otherwise and refuses unresolved conflicts / nothing staged / missing Git identity; `vcs.changes.review` flags secrets before commit; `vcs.workflow.start-feature` blocks dirty tracked trees.
- **Deterministic verification**: every mutation returns structured `verification`/`verified` fields derived from follow-up reads (status, HEAD, branch existence, API GETs). Mutating capabilities report failure codes and evidence instead of relying on raw command output.
- **No shell interpolation**: external processes (`git`, `gh`, `glab`) run with argument lists, disabled interactive prompts/editors/pagers, captured UTF-8 stdout/stderr, timeouts and cancellation support.

## Collaboration with CodeIntelligence

CodeIntelligence (`aio.code-intelligence` + language plugins) owns technology-stack identification, symbol/reference understanding, language diagnostics and source edits. VCS Intelligence owns repository state, branching, commits, diffs, history, remote synchronisation and platform integration.

- `vcs.changes.review` gathers the diff and deterministic risk findings, then (with `analyze=true`, default) invokes the matching CodeIntelligence language diagnostics capability through `IExecutionContext.InvokeAsync` for changed `.cs`, `.py`, `.ts/.tsx` or `.rs` files. If the language plugin or permission is unavailable, the analysis entry reports `success:false`, `available:false` and the review still succeeds.
- Skills direct the LLM to CodeIntelligence (`codeintelligence.symbol.search`, `.read`, `.context`, language diagnostics) for code understanding and edits, and to VCS capabilities for repository operations. Both plugins remain independently maintainable and compose only through AIO MCP capability contracts.
- `aio.vcs-intelligence` declares an optional dependency on `aio.code-intelligence >= 1.3.0`; review analysis degrades gracefully when absent.

## Adding a new vendor extension

1. Create `extensions/<provider>/` with a class-library project referencing `AIO.Sdk` (mirror `extensions/github/AioMcp.Plugins.VcsIntelligence.GitHub.csproj`) and an `aio.plugin.json` declaring:
   - a unique plugin id (`aio.vcs-intelligence.<provider>`),
   - a required dependency on `aio.vcs-intelligence >= 1.0.0` and optional dependency on `aio.code-intelligence >= 1.3.0`,
   - permissions actually used,
   - category, capability and skill contribution lists.
2. Implement `IAioPlugin.Configure`: register a category (parent `software.version-control`), capability classes implementing `ICapability`, embedded skills/procedures and optional context providers.
3. Resolve project/repository coordinates by composing `vcs.repository.inspect` through `IExecutionContext.InvokeAsync`; use core `vcs.*` capabilities for Git operations instead of reimplementing them.
4. Wrap the provider CLI/API with a testable abstraction (see `IVendorCli` in both extensions), validate arguments, gate destructive actions with `confirm=true`, and return structured verification.
5. Add skills/procedures as one Markdown file per skill embedded via `EmbeddedResource` and listed in the catalog + manifest.
6. Add a test project with a fake CLI, manifest/registration consistency tests and add the projects to `VcsIntelligence.slnx`.

## Repository layout

```
AioMcp.Plugins.VcsIntelligence.csproj   core plugin project + aio.plugin.json
VcsIntelligencePlugin.cs                core plugin entry point
Capabilities/                           core capability classes
Domain/                                 Git models, parsers, validators, risk analyzer
Infrastructure/                         process runner, Git runner, JSON helpers
Context/                                vcs.repository.context provider
Skills/VcsSkillCatalog.cs + Content/    core skills + procedures (embedded Markdown)
extensions/github/                      GitHub extension plugin (csproj, manifest, capabilities, skills)
extensions/gitlab/                      GitLab extension plugin (csproj, manifest, capabilities, skills)
tests/                                  xUnit test projects for core, GitHub, GitLab
VcsIntelligence.slnx                    solution
```

## Limitations

- Core capabilities require a non-bare Git worktree inside the project directory. Bare repositories are rejected with `unsupported_repository`.
- History rewriting beyond merge/rebase (reset, filter-repo, reflog recovery commands) is intentionally not exposed; procedures explain safe approaches and require explicit approval plus Git CLI for those cases.
- GitHub/GitLab capabilities require their CLI tools and network access; features restricted by plan/tier/permissions return structured errors or `available:false` guidance. Organisation-level policies, rulesets, merge queues/trains, issue boards, wikis, registries, packages and app management are documented in skills with `glab`/`gh`/UI guidance rather than wrapped as capabilities.
- GitLab merge request inline discussions, reviewers-by-username, assignees and approval rules are not wrapped; GitLab vulnerability API availability depends on tier and token scope.
- Jenkins-style interactive or editor-driven Git flows are not supported because all Git operations run non-interactively.
