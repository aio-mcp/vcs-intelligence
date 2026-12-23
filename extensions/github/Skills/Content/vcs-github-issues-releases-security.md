# GitHub Issues, Releases, Packages and Security

## Issues and templates

- `vcs.github.issue.manage` actions: `create` (title, optional body/labels/assignees), `list` (state/limit, excludes PRs), `view` (issue + comments), `comment`, `close`, `reopen`, `edit` (title/body/labels/assignees). Mutations verify state.
- Issue templates live in `.github/ISSUE_TEMPLATE/*.yml` or `.md` with `name`, `about`, `labels`/`title`/`assignees`; config in `.github/ISSUE_TEMPLATE/config.yml` can disable blank issues and add contact links. Create templates via CodeIntelligence edits and commit them; keep required fields minimal and actionable.
- Discussions: enable `has_discussions` via `vcs.github.repository.manage action=edit`; categories/moderation are configured in the GitHub UI/API (no dedicated capability).

## Releases

- `vcs.github.release.manage`: `list`, `view`, `create` (tag required; optional name/body/draft/prerelease/target_commitish/generate_release_notes), `edit`, `delete` (confirm=true). Publishing verifies by re-reading the release.
- Tag the verified commit first with `vcs.tag.manage` and push with `vcs.sync action=push follow_tags=true`; then create the release. Release notes should highlight user impact, breaking changes and upgrade notes, not just a commit dump.
- Packages: publishing typically happens in CI using `GITHUB_TOKEN` with `packages: write` (Container registry `ghcr.io`, npm, NuGet, Maven). Document registry path, versioning and visibility; package deletion is administrative and not wrapped.

## Security

- `vcs.github.security.inspect`:
  - `dependabot-alerts` (state filter, default open): severity, package, manifest path, advisory summary; enable Dependabot alerts/security updates in repo settings if unavailable.
  - `security-advisories`: repository advisories (GHSA/CVE, severity, state).
  - `repo-security`: visibility/archived state, `security_and_analysis` statuses (secret scanning, push protection, code security) and Dependabot security updates state.
- Remediate alerts by updating/removing vulnerable dependencies, reviewing manifests with CodeIntelligence, committing fixes and running tests. Never ignore high severity alerts without documented user acceptance.
- Secret scanning alerts: revoke/rotate the leaked credential first, then clean repository content per incident process. Never paste secrets into issues, releases or commit messages.

## Webhooks and integrations

- Repository webhooks are managed through `vcs.github.repository.manage` (`create-webhook`/`delete-webhook`, inspect shows hooks). Use HTTPS endpoints, minimal event subscriptions and a secret; never echo the secret.
- GitHub Apps: design least-privilege permissions and subscribe only to required events; installation tokens are short-lived. App creation/installation is done in GitHub settings, not by this plugin.

## Limitations

- Dependabot/code-scanning alert APIs require features enabled and suitable permissions; responses report `available:false` with next steps when unavailable.
- Discussions, Packages, Apps and organisation-level security features are documented guidance rather than wrapped capabilities.
