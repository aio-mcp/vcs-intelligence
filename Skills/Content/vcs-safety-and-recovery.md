# Git Safety and Recovery

## First rule: inspect before acting

Run `vcs.status.inspect` and `vcs.history.inspect` before any recovery. Understanding the current operation (`merge`, `rebase`, `cherry-pick`, `revert`), staged vs unstaged content and branch pointers prevents compounding mistakes.

## Common situations

| Situation | Least destructive response |
|---|---|
| Wrong branch with uncommitted work | `vcs.branch.manage action=create` to a new branch (or `vcs.stash.manage action=push`) before switching |
| Need to pause work | `vcs.stash.manage action=push` with a clear message; restore with `pop` or `apply` |
| Bad local commit, not pushed | Inspect history; create a new correcting commit (`git revert` or a fix commit). Reset/rebase only with explicit approval |
| Committed to wrong branch | Create the intended branch at the commit, then reset the wrong branch only with explicit approval; note pushed commits need revert, not rewrite |
| Broken merge/rebase | `vcs.conflicts.inspect`; resolve or `vcs.integrate action=abort confirm=true` |
| Lost commit after reset/branch delete | Find it in `git reflog` (read-only) or `vcs.history.inspect` on the reflog ref, then create a branch at that commit |
| Accidental stash drop | Recover via `git fsck --unreachable` or reflog if possible; report if unrecoverable |
| Push rejected | `vcs.sync action=fetch` and `vcs.integrate`; never force unless explicitly approved |

## Safety rules

- Prefer new commits and revert over rewriting shared history.
- Before risky operations, create a backup branch (for example with `git branch backup/<name>` if no capability exists) or stash work.
- Never run destructive cleanup (`git clean -fd`, hard reset, force push, branch/tag/stash deletion) without explicit user approval and `confirm=true` where available.
- Untracked files and unstaged changes are not recoverable by Git once deleted; confirm before touching them.
- After recovery, verify status, history shape and tests.

## Limitations

`vcs` capabilities intentionally do not expose history rewriting (reset, filter, force push). If the user requests such a change, explain the implications, obtain explicit approval, and use the narrowest Git command possible with verification afterwards.
