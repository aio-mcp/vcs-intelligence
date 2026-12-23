# Version Control Engineering Playbook

Use this skill as the routing layer for version-control work. It explains the defaults that apply unless the user or the repository says otherwise, and points to the focused skill or procedure to load next.

## Opinionated defaults

1. **Inspect before acting.** Call `vcs.repository.inspect` and `vcs.status.inspect` before branching, committing, syncing or rewriting history.
2. **Existing conventions win.** Branch naming, commit style, merge strategy and protection rules configured in the repository take precedence over generic advice.
3. **Work on a feature branch.** Never commit directly to a protected or primary branch. Start from a clean base and keep one branch per task.
4. **Small, atomic changes.** Separate refactors from behaviour changes and avoid mixing unrelated fixes.
5. **Review before committing.** Inspect staged diffs (`vcs.changes.review`, `vcs.diff.inspect scope=staged`) before creating a commit.
6. **Never commit secrets or generated artefacts.** Flag suspicious files and update `.gitignore` instead.
7. **Verify after every significant operation.** Use the structured `verification` block returned by capabilities and re-read status when unsure.
8. **Destructive or external actions need explicit approval.** Force pushes, branch/tag deletion, stash drop, aborting operations, merging or removing protection require `confirm=true` after the user agrees.

## Task routing

| Task | Load |
|---|---|
| New task or feature | `vcs-procedure-start-task`, `vcs-feature-workflow` |
| Branch operations | `vcs-branching-strategies`, `vcs-procedure-feature-branch` |
| Commit preparation | `vcs-procedure-create-commit`, `vcs-atomic-commits`, `vcs-commit-messages` |
| Diff or review | `vcs-procedure-review-changes`, `vcs-review-changes`, `vcs-code-review` |
| Sync / push / pull | `vcs-procedure-sync-remote`, `vcs-merge-vs-rebase` |
| Conflicts | `vcs-procedure-resolve-conflicts`, `vcs-conflict-resolution` |
| Release | `vcs-procedure-prepare-release`, `vcs-release-management`, `vcs-version-tagging` |
| Recovery | `vcs-procedure-recover-git`, `vcs-safety-and-recovery` |
| GitHub or GitLab platform work | Load the vendor extension skill (`vcs-github-*` or `vcs-gitlab-*`) |

## Division of responsibilities with CodeIntelligence

- **CodeIntelligence owns** language and project identification, symbol and reference understanding, diagnostics and source edits.
- **VCS owns** repository state, branches, commits, diffs, history, remote synchronisation and platform integration.
- Use `vcs.changes.review` to obtain diff context and optional language diagnostics; use `vcs.diff.inspect` for exact patches. Do not re-implement analysis in Git commands.

## Capabilities

Core: `vcs.repository.inspect`, `vcs.status.inspect`, `vcs.branch.manage`, `vcs.diff.inspect`, `vcs.changes.review`, `vcs.commit.validate`, `vcs.commit.create`, `vcs.remote.manage`, `vcs.sync`, `vcs.integrate`, `vcs.conflicts.inspect`, `vcs.conflicts.resolve`, `vcs.history.inspect`, `vcs.tag.manage`, `vcs.stash.manage`, `vcs.ignore.manage`, `vcs.workflow.start-feature`.

Vendor extensions: `vcs.github.*` (GitHub), `vcs.gitlab.*` (GitLab) — each is a separate plugin depending on `aio.vcs-intelligence`.

## Failure handling

- `not_a_git_repository`: confirm the project root is inside a checkout before attempting Git operations.
- `git_unavailable`: Git is missing or not executable; report the limitation rather than fabricating results.
- `confirmation_required`: explain the risk, ask the user, and only retry with `confirm=true` after explicit approval.
- `invalid_arguments`: correct the named argument using the capability schema.
- `permission_denied`: the plugin permissions are not granted; report which permission is missing.
