# GitLab CI/CD: `.gitlab-ci.yml` and Pipelines

## Structure

- Top-level keywords: `stages`, `variables`, `default` (image, before_script, cache, tags, retry, timeout), `workflow:rules`, `include`, `services`, `cache`, `artifacts`.
- Jobs: `stage`, `script`, optional `before_script`/`after_script`, `rules` (preferred over only/except), `needs` (DAG: run jobs early by artifact/dependency), `dependencies`, `artifacts` (paths, expire_in, reports), `cache` (key with lockfile hash, paths), `environment` (name, url, on_stop), `when` (on_success/on_failure/manual/always), `allow_failure`, `retry`, `resource_group`, `tags` for runner selection.
- Reuse: hidden jobs with `.template`, `extends`, YAML anchors sparingly, `include:local/project/template/remote/component`; keep shared CI in versioned templates/components.
- Rules pattern: `rules: - if: '$CI_PIPELINE_SOURCE == "merge_request_event"' - if: '$CI_COMMIT_BRANCH == $CI_DEFAULT_BRANCH'`; add `workflow:rules` to prevent duplicate branch+MR pipelines.
- Predefined variables: `$CI_COMMIT_SHA`, `$CI_COMMIT_BRANCH`, `$CI_DEFAULT_BRANCH`, `$CI_MERGE_REQUEST_IID`, `$CI_PROJECT_DIR`, `$CI_JOB_TOKEN` (limited scope), `$CI_REGISTRY_*` for container registry. Use `$CI_JOB_TOKEN` for registry login (`docker login -u $CI_REGISTRY_USER -p $CI_JOB_TOKEN $CI_REGISTRY`).
- Secrets: project/group CI/CD variables with Protected and Masked flags, environment-scoped variables, external secret managers (Vault etc.) via `id_tokens` OIDC. Never commit secrets or print masked values. Variables are configured in GitLab settings/API (not wrapped; guide the user).
- Runners: GitLab-hosted SaaS runners or self-managed runners with tags; avoid exposing privileged runners to untrusted jobs.

## Capabilities

- `vcs.gitlab.pipeline.inspect`: `status` (latest or by `pipeline_id`), `list` (status filter), `jobs` (status/failure_reason/web_url), `log` (job trace, tail-bounded to `max_log_chars`), `lint` (validates `.gitlab-ci.yml` content or project file via CI Lint API; returns `valid/errors/warnings/jobs`).
- `vcs.gitlab.pipeline.manage`: `run` (ref defaults to current branch; optional string `variables`), `retry` / `cancel` by `pipeline_id` or `job_id`.

## Debugging

1. `pipeline.inspect action=status` → latest pipeline status and id.
2. `action=jobs pipeline_id=<id>` → find failed jobs and `failureReason` (script_failure, runner_system_failure, image_pull_failure...).
3. `action=log job_id=<job>` → read trace tail.
4. Fix config/source with CodeIntelligence; `action=lint`; commit, push; `pipeline.manage action=run` or `retry`, then verify status.

## Limitations

Environments/deployment approvals, manual job play, protected environment access, runner administration and CI variables CRUD are documented guidance rather than wrapped capabilities. Use `glab` commands or GitLab UI with approval.
