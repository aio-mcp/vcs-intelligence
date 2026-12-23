# Feature Branch Workflow

## Default approach

1. **Inspect** the repository with `vcs.repository.inspect` and `vcs.status.inspect`. Note the current branch, default branch, operations in progress and any uncommitted work.
2. **Get to a clean base.** Commit or stash tracked changes before branching. Untracked files may remain, but review them so they are not swept into later commits accidentally.
3. **Start an isolated branch** with `vcs.workflow.start-feature` (`branch`, optional `base`). Use the repository's branch naming convention. If the branch should start from an updated base, fetch first (`vcs.sync action=fetch`) and pass `base=origin/<base>` or integrate first.
4. **Implement in small steps.** Delegate code understanding and edits to CodeIntelligence. Keep refactors separate from behaviour changes when practical.
5. **Review as you go.** Before each commit run `vcs.diff.inspect scope=staged` or `vcs.changes.review scope=staged` and ensure changes are intentional, tested and free of secrets.
6. **Commit atomically** with `vcs.commit.validate` then `vcs.commit.create` (explicit `paths`, not `stage_all`, when unrelated files exist).
7. **Keep current.** Fetch regularly. Integrate the base branch with `vcs.integrate` using merge or rebase according to repository policy. Resolve conflicts with `vcs.conflicts.inspect` / `vcs.conflicts.resolve`.
8. **Sync safely.** Push with `vcs.sync action=push`; if rejected, fetch and integrate instead of forcing.
9. **Publish for review** with the vendor extension (GitHub PR or GitLab MR capabilities) and verify checks and reviews.

## Expected outcome

A focused feature branch containing reviewable commits, integrated with its base, pushed to the remote and linked to a pull/merge request when one is expected.

## Verification

- `vcs.status.inspect` shows the intended branch, no unexpected staged/unstaged/untracked files and no in-progress operations.
- `vcs.diff.inspect scope=branch base=<base>` shows the complete intended change set.
- `vcs.sync action=fetch` followed by status shows local and remote aligned (or explains remaining divergence).

## Limitations

- Background automation, generated files and submodules may require manual coordination.
- If multiple people work on the same branch, coordinate before rebasing or force-with-lease pushing.
