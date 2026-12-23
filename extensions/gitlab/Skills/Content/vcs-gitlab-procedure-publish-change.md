# Procedure: Prepare, Publish and Merge a GitLab Merge Request

**When to load**: when a feature branch should be published to GitLab for review and integration.

## Prerequisites

- `glab` installed and authenticated (`vcs.gitlab.auth.status` shows `authenticated=true`).
- Work committed on a feature branch; `vcs-procedure-prepare-review` done.
- GitLab remote resolvable from Git remotes or explicit `project`.

## Steps

1. **Verify local state**: `vcs.status.inspect` (clean, expected branch, no operation) and `vcs.changes.review scope=branch base=<base> analyze=true`. Fix high-severity findings.
2. **Push**: `vcs.sync action=push`; confirm `verification.remoteContainsHead=true`.
3. **Create/update MR**: `vcs.gitlab.merge-request.create title=... target_branch=<base> [draft=true]`. Description falls back to `.gitlab/merge_request_templates/*.md`. Update description later with `vcs.gitlab.merge-request.update action=edit`.
4. **Inspect**: `vcs.gitlab.merge-request.inspect iid=<iid>` — check `approvals`, `pipelines` (latest status), `summary.unresolvedDiscussions`, `mergeRequest.mergeStatus` and `changes`.
5. **Address feedback**: fix with CodeIntelligence, review, commit, push. Reply with `vcs.gitlab.merge-request.review action=comment body=...`; approve with `action=approve` when appropriate after review.
6. **Keep current**: if target moved, `vcs.sync action=fetch`, `vcs.integrate` per policy, push; resolve conflicts with `vcs.conflicts.*`.
7. **Merge with approval**: confirm approvals, green pipeline and resolved discussions; ask the user; call `vcs.gitlab.merge-request.merge iid=<iid> confirm=true [squash=...] [delete_branch=true] [auto_merge=true] [expected_head_sha=<sha>]`. Verify `merged=true` (or auto-merge pending).
8. **Clean up**: `vcs.sync action=fetch`, switch to target branch, `vcs.sync action=pull strategy=ff-only`, delete merged local branch with `vcs.branch.manage action=delete name=<feature>`.

## Expected outcome

MR with complete description, approvals and green pipeline, merged with confirmation; local target branch updated and feature branch cleaned up.

## Verification

- `vcs.gitlab.merge-request.inspect` confirms state/approvals/pipeline/discussions.
- Merge result `verification.merged=true` (or auto-merge accepted and pending pipeline).
- Target branch local status clean and aligned with remote.

## Limitations

GitLab merge trains, approval rules, reviewer assignment, inline comments, protected environment approvals and group-level settings require GitLab UI/API actions; never bypass protections or merge with failing required pipelines unless explicitly authorized by the user.
