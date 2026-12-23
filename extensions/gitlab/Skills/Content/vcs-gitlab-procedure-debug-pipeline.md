# Procedure: Debug a Failed GitLab Pipeline

**When to load**: when a pipeline fails, is stuck/pending, or needs rerunning after a fix.

## Prerequisites

- `glab` authenticated; project resolved; pipeline id known or discoverable.

## Steps

1. **Pipeline status**: `vcs.gitlab.pipeline.inspect action=status [pipeline_id=<id>]` — get latest/specific pipeline id, status, ref, sha; or `action=list` for recent pipelines (optional status filter).
2. **Jobs**: `vcs.gitlab.pipeline.inspect action=jobs pipeline_id=<id>` — identify failed jobs, stages, `failureReason` and `allowFailure`. Note whether failure blocks the pipeline.
3. **Logs**: `vcs.gitlab.pipeline.inspect action=log job_id=<job>` — read bounded tail (`max_log_chars` default 20000); the result reports `truncated`.
4. **Inspect CI config and source**: load `vcs-gitlab-ci-cd`; use CodeIntelligence to inspect `.gitlab-ci.yml` and failing code, check included templates/components, rules, variables availability (protected variables missing on unprotected branches/MRs), runner tags/capacity, cache keys, artifacts and image availability.
5. **Fix root cause**: edit configuration/code via CodeIntelligence; validate with `vcs.gitlab.pipeline.inspect action=lint` (reads `.gitlab-ci.yml` or `content`); review with `vcs.changes.review`; commit and push.
6. **Rerun or run**: `vcs.gitlab.pipeline.manage action=run ref=<branch>` for a new pipeline, or `action=retry pipeline_id=<id>` / `job_id=<job>` (retry only after fix is pushed or flakiness confirmed). Use `action=cancel` for runaway pipelines/jobs.
7. **Verify**: inspect status/jobs until pipeline status is `success`; report external blockers honestly.

## Expected outcome

Failing job diagnosed, root cause fixed, pipeline green.

## Verification

`pipeline.inspect action=status pipeline_id=<new>` shows `status=success`; failed jobs list empty.

## Limitations

Logs are tail-truncated. Runner infrastructure failures, cluster/agent issues, protected environment approvals and GitLab instance administration are outside plugin scope; report them clearly. Never disable required jobs, loosen rules or skip tests to hide failures.
