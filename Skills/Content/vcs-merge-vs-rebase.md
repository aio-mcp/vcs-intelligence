# Merge versus Rebase

## Rules of thumb

- **Merging** preserves history and is safe for shared branches: `vcs.integrate action=merge` (optionally `no_ff=true` to keep a merge commit).
- **Rebasing** rewrites commits onto a new base, producing linear history: `vcs.integrate action=rebase`. Use it for private feature branches when the team prefers linear history.
- **Never rewrite public/shared history** without explicit agreement; doing so forces collaborators to recover their branches.
- Follow repository policy and existing history shape (`vcs.history.inspect`). If the project consistently uses merge commits or squash merges, match it.

## Updating a feature branch

1. `vcs.sync action=fetch` (prunes by default).
2. `vcs.status.inspect` to see ahead/behind.
3. Choose integration:
   - rebase onto `origin/main` for linear private branch history, or
   - merge `origin/main` into the feature branch if shared or policy requires.
4. If conflicts appear, use `vcs.conflicts.inspect`, edit, `vcs.conflicts.resolve action=stage`, then `vcs.integrate action=continue`.
5. Push. After a rebase you will need `force_with_lease=true` with `confirm=true` and explicit user approval.

## Pull strategies

`vcs.sync action=pull strategy=ff-only` (default) is safest and fails when histories diverge. `strategy=rebase` replays local commits; `strategy=merge` creates a merge commit. Choose deliberately; never let a pull create an accidental merge commit in a linear-history repository.

## Verification

- `vcs.status.inspect` shows no in-progress operations and expected ahead/behind counts.
- `vcs.history.inspect action=log` confirms the history shape the team expects.

## Limitations

Rebasing changes commit hashes; links, signed commits and review threads tied to old commits may need attention. Never force-push without explicit approval and always use `--force-with-lease`.
