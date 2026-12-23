# GitLab Project Management and Protection

## Prerequisites

- GitLab CLI (`glab`) installed and authenticated (`glab auth login` or `GITLAB_TOKEN`/`GL_TOKEN` with `api` scope). Verify with `vcs.gitlab.auth.status`.
- Maintainer/Owner role for protection, members, settings and mirroring.

## Project and settings

- `vcs.gitlab.project.inspect` reads project metadata (id, path, default branch, merge/CI settings, mirroring flags), protected branches and members. Projects are resolved from Git remotes via `vcs.repository.inspect` or explicit `project="group/subgroup/project"`. Self-managed hosts: set `VCS_GITLAB_HOST`.
- `vcs.gitlab.project.manage`:
  - `create`: name required, `path` optional, `visibility` defaults private, `initialize_with_readme` optional. Created in the authenticated user's namespace (namespace_id/group selection is not wrapped).
  - `edit`: description, visibility, default branch, merge method (`merge`/`rebase_merge`/`ff`), squash option, remove-source-branch and merge-requirement toggles.
  - `configure-remote`: composes `vcs.remote.manage` (add/set-url) with the project's HTTP repo URL or explicit `url`.
  - `protect-branch`: branch required; roles `push_access_level`/`merge_access_level` default `maintainer`; `allow_force_push` default false; `code_owner_approval_required` default false.
  - `add-member`: resolves username to user id, assigns role (40=maintainer, 30=developer, 20=reporter, 10=guest, 50=owner). `remove-member` and `unprotect-branch` require explicit approval and `confirm=true`.

## Repository mirroring

- `configure-mirror direction=pull`: sets `mirror=true`, `import_url`, trigger-builds and overwrite-diverged options on the project. Pull mirroring availability depends on tier/self-managed configuration.
- `direction=push`: creates a remote mirror (`/remote_mirrors`) with enabled, protected-branches-only and divergent-ref handling.
- Mirror URLs may contain credentials; capabilities never echo them back. Prefer access tokens stored in GitLab mirror settings/CI variables over embedding secrets in remote URLs.

## Groups, subgroups and permissions

Paths with subgroups (`group/subgroup/project`) are fully supported in API paths. Group membership, subgroups creation, shared groups and SSO/LDAP mapping are managed in GitLab group settings (not wrapped); document manual steps rather than guessing.

## Verification

Every mutation returns `verification.verified`; confirm it and re-inspect. Never remove protections or members without explicit user approval.
