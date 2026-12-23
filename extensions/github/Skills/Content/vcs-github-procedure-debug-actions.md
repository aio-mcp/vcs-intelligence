# Procedure: Debug a Failed GitHub Actions Run

**When to load**: when a GitHub Actions check is failing, pending unexpectedly or needs rerunning.

## Prerequisites

- `gh` authenticated; failing run id or workflow name known.

## Steps

1. **Find the run**: `vcs.github.actions.inspect action=runs [workflow=<file>] [branch=<branch>] [limit=10]`; identify the failing run id, commit SHA and attempt.
2. **Inspect jobs and failed steps**: `action=run run_id=<id>` — read `jobs[].failedSteps` and job conclusions. Note the workflow file from `action=workflows` if needed.
3. **Read logs**: `action=logs run_id=<id> [max_log_chars=20000]` — examine the tail and failure lines; the result reports `truncated` when bounded.
4. **Locate the workflow and source**: load `vcs-github-actions`; inspect `.github/workflows/<file>` and failing source with CodeIntelligence (symbols, diagnostics). Reproduce the failing command locally.
5. **Determine cause**: code failure, missing dependency/cache, wrong trigger/permissions, secret not available on fork PRs, environment protection, flaky runner, timeout or resource limits. Fix the root cause rather than disabling the check.
6. **Apply and verify fix**: edit code/workflow through CodeIntelligence, review with `vcs.changes.review`, commit with `vcs.commit.create`, push with `vcs.sync action=push`.
7. **Rerun or wait**: new push triggers the workflow; for manual workflows use `vcs.github.actions.manage action=dispatch workflow=<file> ref=<branch>`. To rerun the previous run after confirming flakiness/runner issue, `action=rerun run_id=<id> failed_only=true`; to stop a runaway run, `action=cancel run_id=<id>`.
8. **Confirm**: inspect runs/runs until conclusion is `success`; report remaining failures honestly.

## Expected outcome

Root cause identified and fixed, CI run green, or a clear explanation of external blockers.

## Verification

`vcs.github.actions.inspect action=run run_id=<new>` shows `conclusion=success`; no required check left failing/pending.

## Limitations

Logs are truncated to the tail of the selected length; artifacts content, runner infrastructure, organisation secrets and workflow permissions policies cannot be inspected through these capabilities. Never leak secret values found in logs; if a secret was exposed, report it for rotation.
