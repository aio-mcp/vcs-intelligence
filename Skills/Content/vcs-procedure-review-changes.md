# Procedure: Review Staged and Unstaged Changes

**When to load**: before creating a commit, or whenever asked to inspect uncommitted work.

## Prerequisites

- Repository contains uncommitted changes.

## Steps

1. `vcs.status.inspect` — list staged, unstaged, untracked and conflicted files; check branch and operations.
2. Review **staged** changes (what will be committed): `vcs.changes.review scope=staged analyze=true` and `vcs.diff.inspect scope=staged` if exact patch is needed.
3. Review remaining **unstaged** changes if they may belong to the task: `scope=unstaged`.
4. For each finding:
   - high severity (possible secret, sensitive file, conflict marker): fix before committing;
   - medium/low: fix or consciously accept and mention in review notes.
5. Use CodeIntelligence (`codeintelligence.symbol.*`, diagnostics) to verify semantics of changes and tests.
6. Re-run `vcs.changes.review` on the final staged set.
7. Proceed to `vcs-procedure-create-commit` when satisfied, or adjust staging so the commit contains only the intended change.

## Expected outcome

A reviewed, coherent staged change set with no blocking findings.

## Verification

The final `vcs.changes.review` result has no high-severity findings; tests/builds pass; staged file list matches the intended commit.

## Limitations

Heuristic checks can produce false positives or miss issues; they complement, not replace, tests and careful code review. Language diagnostics require the corresponding CodeIntelligence plugin and permissions.
