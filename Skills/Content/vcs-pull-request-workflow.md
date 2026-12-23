# Pull Request and Merge Request Workflows

This vendor-neutral skill covers the review workflow; use the GitHub (`vcs.github.pull-request.*`) or GitLab (`vcs.gitlab.merge-request.*`) extension for platform operations.

## Before opening a request

1. Branch is up to date with the base branch according to team policy.
2. Changes are committed in focused commits with clear messages.
3. Full branch diff reviewed: `vcs.diff.inspect scope=branch base=<base>` and `vcs.changes.review`.
4. Tests and builds pass; required checks are understood.
5. Remote branch pushed with `vcs.sync action=push`.

## A good description

- **Problem / context**: why the change is needed and link to issue/ticket.
- **Approach**: key decisions and trade-offs; note anything intentionally out of scope.
- **How it was tested**: commands run, new tests, manual verification.
- **Risk / migration notes**: breaking changes, configuration, rollback.
- Follow the repository's PR/MR template when one exists.

## During review

- Address comments with focused commits; reply explaining resolutions.
- Re-request review after changes; keep discussions resolvable.
- If the base branch changed, integrate it and resolve conflicts using `vcs.integrate` / `vcs.conflicts.*` per team policy.
- Never dismiss reviews, force-push shared branches or bypass checks without explicit approval.

## Merging

Use the platform extension merge capability with the repository's agreed strategy (merge commit, squash, rebase). Before merging verify required checks and approvals. After merging, verify the merged result and clean up the branch according to policy.

## Limitations

- Platform review rules, approval requirements and merge queues vary by plan and configuration; the extension reports API errors and capability limitations explicitly.
