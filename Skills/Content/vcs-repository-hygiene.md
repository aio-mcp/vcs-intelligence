# Repository Hygiene

## What to keep out of version control

- Build output and caches: `bin/`, `obj/`, `dist/`, `build/`, `target/`, `node_modules/`, `__pycache__/`, `.next/`, coverage output.
- Local environment and secrets: `.env` (except documented examples), credentials, keys, tokens, local database files.
- OS/editor clutter: `.DS_Store`, `Thumbs.db`, `.idea/`, `.vs/`, swap files.
- Large generated binaries and archives.

Use `vcs.ignore.manage` to add patterns and `vcs.ignore.manage action=check paths=[...]` to confirm they match. `vcs.changes.review` flags suspicious files and generated artefacts.

## Already-tracked files

Adding a path to `.gitignore` does not untrack it. If a generated file was committed, it must be untracked (for example `git rm --cached <path>` if no capability covers it) and removed in a commit with a clear explanation. Rewriting existing history to purge secrets requires explicit approval and coordinated cloning.

## Branch and remote hygiene

- Delete merged branches locally with `vcs.branch.manage action=delete` and remotely through the vendor extension after confirming they are merged.
- Prune stale remote-tracking refs with `vcs.sync action=fetch` (default `prune=true`).
- Keep remotes intentional: list with `vcs.remote.manage action=list`; remove obsolete remotes only with `confirm=true`.

## Leaks

If a secret was committed, treat it as compromised: revoke/rotate it first, then remove from the working tree and history with explicit approval. Do not rely on `.gitignore` alone.

## Verification

`vcs.status.inspect` shows no unexpected untracked or modified files; staged review shows no artefacts; `.gitignore` check confirms patterns.
