# GitHub Repository Management and Protection

## Prerequisites

- GitHub CLI (`gh`) installed and authenticated (`gh auth login` or `GH_TOKEN`/`GITHUB_TOKEN`). Verify with `vcs.github.auth.status`.
- Repository admin permission for protection rules, collaborators, webhooks and most settings.

## Inspect first

- `vcs.github.repository.inspect` returns repository metadata/settings, branches, default-branch protection, collaborators and webhooks. Sections that need higher permission are reported `available:false` with the API reason.
- Repository resolution prefers an explicit `repository="owner/repo"`; otherwise it reuses `vcs.repository.inspect` remotes (`github.com` URLs only).

## Repository administration (`vcs.github.repository.manage`)

- `create`: creates under the authenticated user or `organization`; defaults to `private:true`; optional `initialize` adds a README. Then `configure-remote` reuses `vcs.remote.manage` to point the local remote at the new repo.
- `edit`: updates description/homepage/visibility/default branch/merge settings/features/archived. Supply only fields that should change.
- `set-branch-protection`: recommended defaults: required reviews (1+), required status checks (`required_checks`), stale-review dismissal, conversation resolution, enforce admins, block force pushes and deletions. Gather real check names from recent CI runs before configuring.
- `remove-branch-protection`, `remove-collaborator`, `delete-webhook` are destructive/administrative: require explicit user approval and `confirm=true`.
- `add-collaborator`: least privilege (`pull` default recommendation; `push` for contributors; `admin` rarely). Verify the effective permission returned.
- Webhooks: require absolute http(s) URL; secret values are accepted but never echoed; verify existence by hook id.

## Verification

Every mutation returns a `verification` object. Confirm `verified:true`; if false, inspect the returned evidence and fix or report the limitation.

## Limitations

- GitHub Apps installation, organisation-level rulesets, team permissions and enterprise policies are not covered by these capabilities; use the GitHub UI/API directly with appropriate approval and document the action.
- Branch protection API requires admin; some plans/private repos restrict features. Errors are surfaced rather than hidden.

## Security

Never paste tokens or webhook secrets into chat/commits. Rotate any credential that was exposed. Review collaborator and protection changes regularly.
