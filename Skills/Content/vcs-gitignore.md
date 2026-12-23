# Git Ignore Management

## Pattern basics

- `logs/` ignores a directory at any depth; `/logs/` only at repository root.
- `*.log` matches log files anywhere; `!important.log` re-includes a path excluded by an earlier pattern.
- `**/temp` matches nested paths; patterns without a slash also match by basename.
- Comments start with `#`; blank lines are ignored. Trailing spaces need escaping.

Keep shared rules in `.gitignore` (managed here). Use global excludes (`core.excludesFile`) or `.git/info/exclude` for machine-specific files.

## Workflow

1. Inspect current rules: `vcs.ignore.manage action=list`.
2. Add precise patterns: `vcs.ignore.manage action=add patterns=["node_modules/", ".env", "*.log"]`. The capability deduplicates, validates newlines, preserves existing content and verifies all patterns are present.
3. Check paths: `vcs.ignore.manage action=check paths=["node_modules/pkg/index.js", "src/app.cs", ".env.local"]` returns which rule matched (`source`, `line`, `pattern`).
4. Remove obsolete patterns: `action=remove patterns=[...]`; verify `removed` and `notFound`.
5. Review the `.gitignore` diff with `vcs.diff.inspect` and commit it with a normal atomic commit.

## Important

Ignoring a path does **not** untrack files already committed. To stop tracking, the file must be removed from the index and committed as a deletion. Never add `.env`, credentials or keys to version control; if one is already tracked, follow the incident guidance in `vcs-repository-hygiene`.

## Verification

`action=check` reports `ignored=true` with the expected rule for representative paths, and `ignored=false` for files that must remain tracked.
