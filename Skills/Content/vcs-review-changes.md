# Reviewing Changes Before Committing

## Goal

Catch mistakes before they enter history. Review the exact diff that will be committed or shared, not just the list of changed files.

## Review sequence

1. **State**: `vcs.status.inspect` for branch, staged/unstaged/untracked files and in-progress operations.
2. **Scope**: choose the right diff scope with `vcs.diff.inspect` or `vcs.changes.review`:
   - `staged` — what the next commit will contain (most important before committing),
   - `unstaged` — edits not yet staged,
   - `working` — everything uncommitted against HEAD,
   - `branch` with `base` — the full feature branch versus the base branch,
   - `commit` or `range` — historical changes.
3. **Checks**: run `vcs.changes.review` (default `analyze=true`). It reports deterministic findings and, when available, requests CodeIntelligence language diagnostics for changed files:
   - possible secrets or sensitive files,
   - conflict markers,
   - generated/build artefacts,
   - oversized changes or changesets.
4. **Code analysis**: use CodeIntelligence capabilities (`codeintelligence.symbol.search`, `codeintelligence.symbol.read`, `codeintelligence.symbol.context`, language diagnostics) to understand surrounding code and verify correctness instead of guessing from the patch alone.
5. **Fix and re-review** until high-severity findings are resolved or explicitly accepted with justification.

## Checklist

- The change matches the stated task; unrelated edits are removed or split.
- No secrets, credentials, `.env` files or private keys.
- No debug leftovers, merge markers or generated output.
- Tests cover new behaviour and existing tests likely still pass.
- Public API, configuration, migrations and documentation updated where needed.
- Error handling, edge cases and backwards compatibility considered.

## Limitations

`vcs.changes.review` performs deterministic heuristics and optional diagnostics; it is not a substitute for tests or careful human/LLM code review. CodeIntelligence analysis may be unavailable if its plugin or permissions are not installed; the review result then marks `codeIntelligence.status` accordingly.
