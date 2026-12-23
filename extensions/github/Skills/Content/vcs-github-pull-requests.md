# GitHub Pull Requests

## Capabilities

- `vcs.github.pull-request.create`: title required; `head` defaults to current branch via `vcs.status.inspect`; `base` defaults to repository default branch; `body` falls back to the repository PR template; `draft=true` for work in progress.
- `vcs.github.pull-request.inspect`: metadata, files (with patches), reviews and check runs; each optional section reports availability errors separately.
- `vcs.github.pull-request.review`: `approve`, `request-changes`, `comment` (submit a review), `add-comment` (general issue comment, or inline when `path` + `line` are given), `request-reviewers`.
- `vcs.github.pull-request.update`: `edit` title/body/base, `ready`/`draft` (GraphQL draft-state mutations), `add-labels`/`remove-labels`, `close`/`reopen`.
- `vcs.github.pull-request.merge`: `method` merge/squash/rebase, optional `commit_title`/`commit_message`, `expected_head_sha`, `delete_branch` (default true for same-repo branches), requires `confirm=true`.

## Workflow

1. Ensure local work is committed, reviewed (`vcs.changes.review`) and pushed (`vcs.sync action=push`).
2. Create the PR with a clear description: problem, approach, testing, risks, linked issues.
3. Inspect checks/reviews with `vcs.github.pull-request.inspect`; never claim checks pass without inspecting them.
4. Address feedback with new commits; reply/resolve comments; update the description when scope changes.
5. If the base moved, integrate it locally (`vcs.integrate`) following policy, push, and re-check.
6. Before merging: required approvals present, required checks passing, conversations resolved. Ask the user, then call merge with `confirm=true`; verify `merged=true`. Clean up locally with `vcs.sync action=fetch` and branch deletion.

## Limitations

- GitHub enforces branch protection, required reviews and checks; capabilities surface 403/405/409 responses and never bypass them.
- Head branch deletion only runs for branches in the same repository; fork branches are left in place with a warning.
- Draft/ready uses GraphQL mutations via `gh api graphql`.
- Merge queues, auto-merge, stacked PRs and rulesets are not wrapped; configure via GitHub UI/API with approval.
