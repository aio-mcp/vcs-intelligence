# Release Management

## Preconditions

Know the version scheme (SemVer, CalVer, vendor convention), release branch policy, required approvals/checks and whether tags are annotated or signed. Inspect previous releases and tags with `vcs.history.inspect` and `vcs.tag.manage action=list`.

## Steps

1. **Verify state**: `vcs.status.inspect` on the intended release branch; working tree clean; no operations in progress.
2. **Synchronise**: `vcs.sync action=fetch` and confirm the branch matches `origin/<branch>`.
3. **Determine version and changes** from commits since the previous tag (`vcs.history.inspect`), changelog or version files. Follow the repository's existing convention.
4. **Verify quality**: run the project's build/tests/checks and review the release diff. Do not tag a failing commit.
5. **Update release metadata** (version file, changelog) through CodeIntelligence edits and commit it with a clear message.
6. **Create the tag**: `vcs.tag.manage action=create name=<tag> target=<commit> message="<release summary>"` (annotated; add `sign=true` when the repository signs tags and a key is configured).
7. **Publish**: `vcs.sync action=push` (include `follow_tags=true` for annotated tags) and verify the remote accepted the commit and tag.
8. **Vendor release**: use the GitHub or GitLab release capability to create the release from the tag, then verify it.

## Verification

- Tag points at the intended commit (`vcs.tag.manage action=list`).
- Remote branch and tag exist; local status is clean and not ahead.
- Vendor release URL/state returned and confirmed.

## Limitations

- Signing requires configured GPG/SSH keys and may fail in headless environments; report the error rather than skipping verification silently.
- Some repositories require release PRs or protected tag rules; follow them instead of bypassing controls.
