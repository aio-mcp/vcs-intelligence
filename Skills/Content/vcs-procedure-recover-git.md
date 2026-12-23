# Procedure: Recover from a Common Git Mistake

**When to load**: after an accidental reset, wrong-branch commit, bad rebase/merge, accidental deletion or lost-looking work.

## Prerequisites

- Stop destructive actions; do not delete untracked files or overwrite `.git` before inspecting.

## Steps

1. **Diagnose** without changing state: `vcs.status.inspect` and `vcs.history.inspect action=show/log`. Check `operationsInProgress` and `conflicts`.
2. **Pick the least destructive recovery**:
   - *Uncommitted work at risk*: `vcs.stash.manage action=push message="wip before recovery"` (include untracked if needed) before switching/rebasing.
   - *Need another branch*: `vcs.branch.manage action=create name=<name> [start_point=<commit>]` preserves the current commit before moving a branch.
   - *Bad local commit not shared*: create a corrective change and commit; reset only with explicit user approval (Git CLI required; no capability exposes reset).
   - *Bad merge/rebase*: `vcs.conflicts.inspect`; resolve, or `vcs.integrate action=abort confirm=true` with explicit approval.
   - *Lost commit*: locate it via `git reflog` (read-only shell) or inspect hashes from previous structured results, then create a branch at that commit with `vcs.branch.manage action=create start_point=<hash>`.
   - *Accidental branch deletion*: find the tip commit in reflog or earlier history, recreate branch at that commit.
3. **Apply recovery** using capabilities where they exist; for history rewriting or reset, explain the risk, get explicit approval, run the narrowest Git command and verify immediately.
4. **Validate**: `vcs.status.inspect`, `vcs.history.inspect`, build/tests and `vcs.changes.review` on any recovered diff.
5. **Communicate**: report what was recovered, what was changed, and any data that could not be recovered.

## Expected outcome

Work restored or the repository returned to a valid, understood state with no destructive surprises.

## Verification

Status, history and tests confirm the expected commit/branch; no operations in progress; user's unrelated changes intact.

## Limitations

Untracked files deleted outside Git, dropped stash entries without reflog reachability, and force-pushed remote commits may be unrecoverable. Capabilities intentionally omit reset/clean/force-push; use Git CLI only with explicit approval and verification.
