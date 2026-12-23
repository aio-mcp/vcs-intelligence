# Procedure: Prepare and Publish a Release

**When to load**: when asked to cut, tag or publish a release from Git.

## Prerequisites

- Agreed version number/tag and release branch (usually primary branch).
- Required tests/checks pass; credentials for pushing and publishing are available.

## Steps

1. **Inspect**: `vcs.status.inspect` on the release branch; confirm clean tree, no operations, and position against remote. Check `vcs.repository.inspect` for repository conventions.
2. **Fetch**: `vcs.sync action=fetch`; if behind, integrate according to policy before tagging.
3. **Review changes since last release**: list tags (`vcs.tag.manage action=list`), inspect history (`vcs.history.inspect action=log limit=100`), draft release notes from merged changes. Locate version files/changelog via CodeIntelligence.
4. **Verify build/tests** and review the release diff. Stop if anything fails.
5. **Update version/changelog** if the repository tracks them, review and commit atomically via `vcs.procedure create-commit` conventions.
6. **Tag**: `vcs.tag.manage action=create name=<tag> target=HEAD message="<release summary>"` (add `sign=true` when required and a signing key exists).
7. **Push**: `vcs.sync action=push follow_tags=true`; verify push success and tag presence on remote with `git ls-remote --tags` if needed (no dedicated capability).
8. **Publish vendor release**: GitHub `vcs.github.release.manage action=create tag=<tag> ...` or GitLab `vcs.gitlab.release.manage action=create tag_name=<tag> ...`; for GitHub Pages/docs deployments follow the vendor Pages/CI configuration.
9. **Verify**: vendor release exists and points at the tag; tag resolves to the verified commit; local status clean.

## Expected outcome

A verified release tag on the release commit, pushed to the remote, with published release notes/artefacts.

## Verification

Structured outputs: tag create `verification.exists=true`; push `verification.remoteContainsHead=true`; vendor release returned with URL/state.

## Limitations

Package publishing and registry release jobs are platform/CI-specific; use vendor capabilities and CI where available. Never move or delete a published tag without explicit approval.
