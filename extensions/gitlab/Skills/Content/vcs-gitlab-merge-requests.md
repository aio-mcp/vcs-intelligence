# GitLab Merge Requests

## Capabilities

- `vcs.gitlab.merge-request.create`: title required; `source_branch` defaults to current branch; `target_branch` defaults to project default branch; `description` falls back to the first `.gitlab/merge_request_templates/*.md`; `draft=true` prefixes `Draft: `; optional `squash`, `remove_source_branch`, `labels`.
- `vcs.gitlab.merge-request.inspect`: MR metadata, `merge_status`/`detailed_merge_status`, approvals, pipelines, discussions (resolved/unresolved) and changes. Sections report availability errors separately.
- `vcs.gitlab.merge-request.review`: `approve`, `unapprove`, `comment` (note). Approvals are verified via the approvals endpoint. Inline diff comments and blocking threads are not wrapped; use GitLab UI/API with approval for those.
- `vcs.gitlab.merge-request.update`: `edit` title/description/target_branch, `draft`/`ready` (title prefix), `add-labels`/`remove-labels`, `close`/`reopen`.
- `vcs.gitlab.merge-request.merge`: requires `confirm=true`; optional `squash`, `delete_branch` (default true), `auto_merge=true` sets `merge_when_pipeline_succeeds`, optional `expected_head_sha`. Verifies merged state; if auto-merge is pending, reports it awaiting pipeline.

## Workflow

1. Commit on a feature branch, review with `vcs.changes.review`, push with `vcs.sync action=push`.
2. Create MR with clear description (problem, approach, tests, risks, linked issues with `Closes #id`).
3. Inspect approvals/pipeline/discussions; address feedback with new commits.
4. If target branch moved, integrate locally (`vcs.integrate`) per policy, push, re-check.
5. Before merging confirm required approvals, green pipeline and resolved discussions; ask the user, then call merge with `confirm=true` and verify `merged=true`.
6. Update local target branch (`vcs.sync action=fetch`, switch, `pull strategy=ff-only`) and delete merged feature branch.

## Merge trains and strategies

GitLab merge trains and auto-merge are project settings; `auto_merge=true` requests merge-when-pipeline-succeeds, which is the building block. Merge method (merge/rebase/fast-forward) is enforced by project settings; GitHub-style squash is controlled per-merge. Protected branches, approvals and pipeline rules are enforced by GitLab—never bypassed.

## Limitations

- Reviewer assignment by username, assignees, milestones on MRs, approval rules and inline discussions are not wrapped; use project settings/API with approval.
- `glab` must be authenticated with sufficient API scope; errors surface as structured failures.
