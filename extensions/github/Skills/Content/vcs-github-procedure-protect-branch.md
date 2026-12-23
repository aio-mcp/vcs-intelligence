# Procedure: Protect a GitHub Branch

**When to load**: when hardening `main`/release branches or reviewing repository safety settings.

## Prerequisites

- Repository admin permission; `gh` authenticated.
- Known primary branches and CI check names (from recent Actions runs or workflow job names/contexts).

## Steps

1. **Inspect**: `vcs.github.repository.inspect` — confirm repository slug, default branch, existing protection, branches and collaborators. `vcs.branch-protection` gives recommended defaults.
2. **Agree policy with the user**: required approving reviews (typically 1-2), required status checks, stale review dismissal, code owner review, conversation resolution, enforce admins, restrict force pushes/deletions, linear history if required. Do not over-restrict a solo repository without agreement.
3. **Apply protection**: `vcs.github.repository.manage action=set-branch-protection branch=<branch> required_reviews=<n> required_checks=[...] ...`. Include real check names; missing check names block merges forever.
4. **Verify**: check returned `verification.verified=true` and re-inspect protection. If API rejects (e.g., check name invalid or permission denied), correct and retry or report.
5. **Collaborators**: use `action=add-collaborator` with least privilege; review existing collaborators from inspect; remove only with explicit approval and `confirm=true`.
6. **Removal or exceptions**: `action=remove-branch-protection branch=<branch> confirm=true` only with explicit user approval. Never bypass or dismiss required controls silently.

## Expected outcome

Primary branch protected with agreed reviews/checks and force-push/deletion restrictions verified; collaborators have appropriate access.

## Verification

`vcs.github.repository.inspect` protection section shows expected review count, checks, enforce_admins and force-push/deletion restrictions; `verification.verified=true` from the apply call.

## Limitations

Organisation-level rulesets, repository roles, CODEOWNERS file content and merge queue settings are not wrapped. CODEOWNERS should be created/reviewed via CodeIntelligence edits and normal commits. Some protections require GitHub Pro/Team/Enterprise for private repositories.
