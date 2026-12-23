# Procedure: Prepare, Publish and Merge a GitHub Pull Request

**When to load**: when a feature branch should be published to GitHub for review and integration.

## Prerequisites

- `gh` installed and authenticated (`vcs.github.auth.status` shows `authenticated=true`).
- Work is committed on a feature branch; `vcs-procedure-prepare-review` completed.
- GitHub remote matches `repository` or is resolvable from Git remotes.

## Steps

1. **Verify local state**: `vcs.status.inspect` (clean tree, expected branch, no operation in progress) and `vcs.changes.review scope=branch base=<base> analyze=true`. Address high-severity findings.
2. **Push branch**: `vcs.sync action=push`; confirm `verification.remoteContainsHead=true`.
3. **Create or update the PR**: `vcs.github.pull-request.create title=... base=<base> [draft=true]` (head defaults to current branch; body falls back to repository template). For subsequent description updates use `vcs.github.pull-request.update action=edit`.
4. **Inspect PR state**: `vcs.github.pull-request.inspect number=<n>` — check `checks.failing/pending`, mergeability and existing reviews. Report pending/failing checks rather than assuming success.
5. **Request review**: `vcs.github.pull-request.review action=request-reviewers reviewers=[...]`.
6. **Respond to feedback**: implement fixes, review and commit locally, `vcs.sync action=push`. Reply with `vcs.github.pull-request.review action=add-comment` (or inline with path/line) and re-request review after changes.
7. **Keep current**: if the base branch moved, `vcs.sync action=fetch`, integrate base with `vcs.integrate` per policy, push. If push is rejected, never force; integrate instead.
8. **Merge with approval**: confirm required reviews and checks pass, ask the user, then call `vcs.github.pull-request.merge number=<n> method=<merge|squash|rebase> confirm=true [expected_head_sha=<head>]`. Verify `merged=true` and merge commit.
9. **Clean up and update local base**: `vcs.sync action=fetch`; switch to base (`vcs.branch.manage action=switch name=<base>` if clean) and `vcs.sync action=pull strategy=ff-only`; delete merged local feature branch with `vcs.branch.manage action=delete name=<feature>`.

## Expected outcome

PR created/updated with complete description, checks and reviews handled, merged with confirmed method, local base updated and branch cleaned up.

## Verification

- PR inspect shows expected state/checks/reviews; merge result `verification.merged=true`.
- `vcs.status.inspect` on base branch shows clean, aligned with remote.
- Protected branch/required review/check rules are never bypassed.

## Limitations

GitHub rulesets, merge queues, auto-merge and organisation policies (outside classic branch protection API coverage) require UI/API actions. If the head branch is from a fork, it is not deleted automatically.
