# Procedure: Prepare Changes for Review

**When to load**: when a feature branch is ready to be pushed and reviewed, or before requesting re-review.

## Prerequisites

- Work is committed on a feature branch.
- The base branch name is known (for example `main`).

## Steps

1. **Check branch state**: `vcs.status.inspect` — confirm branch, clean working tree and no operations in progress.
2. **Review the full branch diff**: `vcs.diff.inspect scope=branch base=<base>` and `vcs.changes.review scope=branch base=<base> analyze=true`.
3. **Inspect commit series**: `vcs.history.inspect action=log ref=<base>..HEAD` (or log HEAD) to check messages and atomicity. Fix fixup commits or messages if needed before publishing.
4. **Resolve findings**: fix high-severity review findings, run relevant builds/tests and CodeIntelligence diagnostics, and commit fixes. Re-run step 2 until clean or findings are consciously accepted.
5. **Synchronise base**: fetch (`vcs.sync action=fetch`), compare with `origin/<base>`, and integrate using repository policy (`vcs.integrate`). Resolve conflicts via `vcs-procedure-resolve-conflicts`.
6. **Push**: `vcs.sync action=push`. Verify `verification.remoteContainsHead=true`.
7. **Open or update the pull/merge request** with the vendor extension capability, using the repository template and including problem, approach, testing and risk notes. Request reviewers.
8. **Verify the platform state**: PR/MR exists, targets the correct base, checks are running/passing, description is complete.

## Expected outcome

A reviewable pull/merge request with a clean, scoped diff, clear commits, passing checks and complete context.

## Verification

- Branch diff matches intended scope.
- `vcs.status.inspect` shows no unpushed commits and clean tree.
- Vendor inspect capability shows open PR/MR with correct base/head.

## Limitations

Cannot guarantee external CI results; report pending or failing checks. Repository templates, required reviewers and protection rules override generic defaults.
