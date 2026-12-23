# Git Fundamentals and Repository Management

## Model

- **Working tree**: files on disk.
- **Index (staging area)**: the snapshot the next commit will record. `vcs.status.inspect` separates `staged` from `unstaged`.
- **Repository**: commits, branches, tags and remotes stored under `.git`.
- **HEAD**: the current commit or branch. Detached HEAD means HEAD points directly to a commit; create a branch before committing new work.
- **Upstream**: the remote-tracking branch associated with a local branch. `ahead` and `behind` come from `vcs.status.inspect`.
- **Remote-tracking refs** (for example `origin/main`) are cached observations of the remote until `vcs.sync action=fetch` updates them.

## Everyday operations

| Intent | Capability |
|---|---|
| Discover repository and conventions | `vcs.repository.inspect` |
| Read working tree and index state | `vcs.status.inspect` |
| List/create/switch/rename/delete branches | `vcs.branch.manage` |
| Inspect changes | `vcs.diff.inspect`, `vcs.changes.review` |
| Create and validate commits | `vcs.commit.validate`, `vcs.commit.create` |
| Configure remotes | `vcs.remote.manage` |
| Fetch/pull/push | `vcs.sync` |
| Read history | `vcs.history.inspect` |
| Tags, stash, ignore rules | `vcs.tag.manage`, `vcs.stash.manage`, `vcs.ignore.manage` |

Prefer these capabilities over raw shell `git` commands: they validate arguments, avoid option injection, disable interactive prompts and return structured verification.

## Safety rules

1. Check `operationsInProgress` before starting merge, rebase, pull or branch creation.
2. Never run history-rewriting operations on shared branches without explicit approval.
3. Never use `--no-verify` unless the user explicitly asks; failing hooks are signals, not obstacles.
4. Avoid `stage_all` when unrelated or untracked files exist; stage explicit paths.
5. Confirm Git identity (`user.name`, `user.email`) is configured before committing.

## Limitations

- Working-tree capabilities require a non-bare repository inside the AIO project directory.
- Multi-line command output is truncated in error messages; use structured result fields where available.
- Git hooks that prompt interactively cannot run because editors and terminals are disabled; fix the hook or use `no_verify` only with approval.
