# Procedure: Resolve Merge, Rebase or Stash Conflicts

**When to load**: when `vcs.integrate`, `vcs.sync pull` or `vcs.stash.manage pop/apply` reports `outcome=conflicts`.

## Prerequisites

- An operation with unresolved conflicts is in progress.
- The user wants the work integrated (not discarded).

## Steps

1. `vcs.conflicts.inspect` — read `operationsInProgress`, each conflicted path, its `status`, index `stages` (1 base, 2 ours, 3 theirs) and marker counts.
2. For a deep semantic decision use CodeIntelligence symbol/reference tools and tests to understand both sides.
3. Edit each conflicted file to the correct combined result; remove all markers. Do not blindly pick a side.
4. Validate: build/tests, `vcs.changes.review` (confirm no conflict marker findings and no secrets).
5. Mark files resolved: `vcs.conflicts.resolve action=stage paths=[...]`. If one side is definitively correct and the user agrees, `action=take_ours|take_theirs` with `confirm=true` is allowed.
6. Check `remainingCount`. If zero, call `vcs.integrate action=continue` (for merge, rebase, cherry-pick or revert). For a stash-pop conflict, verify the stash entry and commit or stash the resolved state.
7. A rebase may stop on subsequent commits with new conflicts: repeat steps 1-6.
8. Abort only with explicit user approval: `vcs.integrate action=abort confirm=true`. The pre-operation branch state is restored.

## Expected outcome

Conflicts resolved with intended behaviour preserved, operation completed, no markers left.

## Verification

`vcs.conflicts.inspect` reports `conflictCount=0` and `operationsInProgress=[]` after continuing; `vcs.status.inspect` is clean or contains only intended changes; tests pass.

## Limitations

Semantic conflicts (both sides compile individually but combined logic is wrong) cannot be detected automatically — tests and review are required. `skip` discards a commit's changes and requires `confirm=true`.
