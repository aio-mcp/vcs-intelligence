# Version Tagging

## Naming

Follow existing tags (inspect with `vcs.tag.manage action=list`). SemVer releases commonly use `v1.2.3`; pre-releases `v1.2.3-rc.1`. Do not reuse or move published version tags.

## Lightweight vs annotated vs signed

- **Lightweight**: a ref only; acceptable for private markers.
- **Annotated** (recommended for releases): stores tagger, date and message. Created when `message` is supplied.
- **Signed**: annotated and cryptographically signed (`sign=true`); requires a configured signing key and a message.

## Operations

- List: `vcs.tag.manage action=list` returns name, type, target commit, date, subject and tagger.
- Create: `vcs.tag.manage action=create name=<tag> [target=<commit>] [message=<text>] [sign=true]`.
- Delete local: `vcs.tag.manage action=delete name=<tag> confirm=true` — requires explicit user approval.
- Push tags: `vcs.sync action=push follow_tags=true` pushes annotated tags reachable from the pushed commit. For a specific tag not reachable, the generic `git push <remote> <tag>` may be needed; report that limitation rather than silently skipping.

## Checks

- Confirm the target commit is the verified release commit (`vcs.history.inspect action=show commit=<ref>`).
- After creation, verify the tag exists and points to the expected commit.
- Deleting or force-updating a remote tag breaks traceability; only do so with explicit approval, and note that clones may retain the old tag.

## Limitations

`vcs.tag.manage` manages local tags only. Remote tag creation/deletion is part of the push workflow; GPG signing depends on local configuration.
