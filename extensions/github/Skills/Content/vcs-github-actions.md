# GitHub Actions: Workflows and Troubleshooting

## Workflow file essentials

- Location: `.github/workflows/<name>.yml`. Start with a clear `name`, minimal `on:` triggers (branch/path filters, `workflow_dispatch` inputs, `pull_request`), and explicit `permissions:` (default deny: `contents: read`; add only what each job needs).
- Jobs run on `runs-on` runners (GitHub-hosted or self-hosted labels); use `needs:` for dependencies, `strategy.matrix` for variants and `concurrency` to cancel stale runs.
- Pin third-party actions to a full commit SHA (with version comment) for supply-chain safety. Prefer official actions for checkout, setup and artifact upload/download.
- Secrets: `${{ secrets.NAME }}` from repository/environment/org secrets; never hard-code secrets or echo them. Use `GITHUB_TOKEN` with least permissions or OIDC (`id-token: write`) for cloud auth.
- Cache dependencies with `actions/cache` or setup actions' built-in caching; upload artifacts with `actions/upload-artifact`; use `if: always()` where artifacts/logs must be collected on failure.
- Reusable workflows use `on: workflow_call` and are invoked with `uses: ./.github/workflows/x.yml` and `secrets: inherit` only when needed.
- Repository secrets/variables are configured in GitHub settings or with `gh secret set` / `gh variable set` (no dedicated capability; report when manual configuration is needed).

## Debugging a failed run

1. `vcs.github.actions.inspect action=runs [workflow=...]` — identify the failing run id and status.
2. `vcs.github.actions.inspect action=run run_id=<id>` — inspect jobs and `failedSteps`.
3. `vcs.github.actions.inspect action=logs run_id=<id>` — read bounded logs (tail kept; failed-job logs first).
4. Reproduce locally using the same command/toolchain; inspect source and YAML with CodeIntelligence; fix root cause.
5. Commit and push the fix (`vcs.changes.review` then `vcs.sync action=push`); `vcs.github.actions.manage action=rerun run_id=<id>` reruns failed jobs (or all jobs with `failed_only=false`). `action=dispatch` triggers `workflow_dispatch` workflows; `action=cancel` stops a run.
6. Verify the new run conclusion is `success` via inspect.

## Limitations

- `action=logs` uses `gh run view --log-failed` then falls back to `--log`; output is truncated to the tail within `max_log_chars` (default 20000).
- Log downloads, artifacts content, job matrices and runner administration are not wrapped; use `gh` CLI/web with approval.
- Never rerun repeatedly to mask flakiness; diagnose the failure.
