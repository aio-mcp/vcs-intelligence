# Procedure: Configure `.gitlab-ci.yml` for a Project

**When to load**: when creating or modernising GitLab CI/CD configuration for a project.

## Prerequisites

- Project toolchain, build/test commands and target deployment environments understood (use CodeIntelligence project inspection).
- `glab` authenticated; ability to commit `.gitlab-ci.yml` and push.

## Steps

1. **Discover**: inspect project files and existing CI config (`.gitlab-ci.yml`, included templates, `.gitlab/ci/`). Run `vcs.gitlab.pipeline.inspect action=status`/`action=list` to see current pipeline behavior.
2. **Design minimal pipeline**: define `stages` (build, test, package, deploy as needed); one clear job per responsibility; `default` image/tags; explicit `rules` or `workflow:rules` (avoid duplicate branch + MR pipelines); `needs` where parallelism helps.
3. **Add reliability**: dependency caching keyed on lockfiles, artifacts with `expire_in` passed between stages, `retry` only for transient failures, `timeout` guard, `resource_group` for deployments.
4. **Secrets and environments**: use Protected/Masked CI/CD variables or OIDC (`id_tokens`) instead of plaintext; define `environment` (name/url) for deployments and production approval rules. Document variables the user must configure in GitLab settings.
5. **Write config via CodeIntelligence**, then **lint**: `vcs.gitlab.pipeline.inspect action=lint` (validates project `.gitlab-ci.yml`); fix all errors/warnings.
6. **Review and commit**: `vcs.changes.review`, `vcs.commit.create` (atomic, clear message), `vcs.sync action=push`.
7. **Run and verify**: `vcs.gitlab.pipeline.manage action=run ref=<branch>` (optional variables); inspect `action=status`, `action=jobs`; fix until green.
8. **Document**: update README/CONTRIBUTING with pipeline stages, required variables, how to run locally and deployment procedure.

## Expected outcome

Linted, committed, passing `.gitlab-ci.yml` with clear stages, caching/artifacts, least-privilege secrets handling and documented operations.

## Verification

`action=lint` reports `valid=true`; run pipeline reaches `success`; jobs and artifacts exist as expected.

## Limitations

Runner registration, group-level CI/CD variables, protected environments, instance-level templates and merge train settings are configured in GitLab UI/API. Tier-gated features (merge trains, security scanners, environments) may be unavailable; report limitations.
