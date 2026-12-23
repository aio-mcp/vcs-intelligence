# Merge Conflict Resolution

## Understand the state

Run `vcs.conflicts.inspect`. It reports:
- `operationsInProgress`: `merge`, `rebase`, `cherry-pick`, `revert` or `bisect`,
- each conflicted `path` with conflict `status` (for example `both_modified`, `deleted_by_them`),
- index `stages`: 1 = base, 2 = ours (current branch), 3 = theirs (incoming),
- conflict marker counts in the working file.

During a rebase, "ours" is the branch being rebased onto and "theirs" is the commit being replayed — the opposite of an intuitive reading. Verify before choosing a side.

## Resolve safely

1. Open each conflicted file and understand both sides; use CodeIntelligence symbol/reference tools to understand callers and tests.
2. Edit the file to preserve intended behaviour from both sides. Remove every `<<<<<<<`, `=======`, `>>>>>>>` marker.
3. Build and run relevant tests; use `vcs.changes.review` to confirm no markers remain.
4. Mark resolved files explicitly: `vcs.conflicts.resolve action=stage paths=[...]`.
5. Only when one side is definitively correct and the user agrees, use `take_ours` or `take_theirs` with `confirm=true` — the other side is discarded from the working file.
6. Continue the operation with `vcs.integrate action=continue`. During rebase this may stop at the next conflicted commit; repeat.
7. If resolution is wrong, `vcs.integrate action=abort confirm=true` restores the pre-operation state (after explicit approval).

## Special cases

- **Deleted by them**: decide whether the deletion is intentional; delete or keep the file.
- **Both added**: combine content as a new file.
- **Renames**: Git may report conflicts at the renamed path; inspect stages for both paths.
- **Stash pop conflicts**: resolve and stage, then verify the stash entry; pop does not drop the stash when it conflicts.

## Verification

`vcs.conflicts.inspect` returns `conflictCount: 0`; `vcs.status.inspect` shows no `operationsInProgress`; the build and tests pass.
