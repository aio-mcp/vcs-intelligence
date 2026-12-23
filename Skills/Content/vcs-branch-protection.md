# Branch Protection and Repository Safety

## Why protect branches

Protected branches prevent accidental force pushes, deletion, unreviewed code and failing checks from reaching shared or release lines. Configure them together with team workflow and CI, not as a substitute for either.

## Recommended defaults for primary branches

- Require pull/merge requests before merging; disallow direct pushes.
- Require at least one approval (two for sensitive repositories) and dismissal/stale-approval handling when new commits arrive.
- Require status checks (CI, tests, security scans) to pass and branch to be up to date.
- Require conversation resolution; require signed commits when the organisation mandates it.
- Block force pushes and branch deletion.
- Restrict who can push, merge or dismiss reviews; apply rules to administrators when appropriate.

## Least-privilege collaborators

Grant read access by default; writers only where needed; maintainers/admins sparingly. Review access regularly; removing collaborators requires explicit approval.

## Platform capabilities

- GitHub: `vcs.github.repository.manage action=set-branch-protection` / `remove-branch-protection` and collaborator actions; verify with `vcs.github.repository.inspect`.
- GitLab: `vcs.gitlab.project.manage action=protect-branch` / `unprotect-branch` and member actions; verify with `vcs.gitlab.project.inspect`.

Removing protection is an administrative, security-sensitive change; require explicit user approval and `confirm=true` where supported.

## Safe workflow reminders

Never bypass protections with force pushes or admin overrides unless explicitly instructed. Verify rules after changes and document why they exist. Signing keys and secrets belong in vendor secret stores or environment variables, never in the repository.
