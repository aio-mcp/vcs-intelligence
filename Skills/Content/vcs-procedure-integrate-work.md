# Procedure: Complete and Integrate Development Work

**When to load**: when implementation and local review are finished and the change should be merged.

## Prerequisites

- Feature branch committed, reviewed and pushed.
- Vendor CLI (`gh` or `glab`) installed and authenticated for platform steps.

## Steps

1. **Final local verification**: `vcs.status.inspect` (clean, no operations), run tests/build and `vcs.changes.review` on branch diff vs base.
2. **Push and open/update request**: `vcs.sync action=push`; create/update PR (`vcs.github.pull-request.create` / `update`) or MR (`vcs.gitlab.merge-request.create` / `update`), linking the issue and adding context.
3. **Monitor checks and review**: inspect with vendor inspect capability (`vcs.github.pull-request.inspect` / `vcs.gitlab.merge-request.inspect`). Address feedback with new commits; resolve threads; re-request review.
4. **Keep branch current**: if required or behind base, fetch and integrate base (`vcs.integrate`) following policy; resolve conflicts with the conflict procedure; push again.
5. **Merge through the platform**: wait for required approvals and checks, then call vendor merge capability with the agreed method (merge/squash/rebase; GitLab optional auto-merge when pipeline succeeds). Confirm the result reports merged state and commit.
6. **Clean up**: verify local `main`/default branch is updated (`vcs.sync action=fetch` then switch/pull); delete the merged feature branch locally and remotely where policy allows; confirm final state.

## Expected outcome

Change merged into the base branch through review, checks green, branches cleaned up.

## Verification

- Vendor inspect reports merged state/commit/time.
- `vcs.status.inspect` on updated base branch shows remote alignment and no stale feature branch changes.
- Post-merge checks/CI on the base branch pass where visible.

## Limitations

Protected branches, required reviews, merge queues and merge trains may block direct merge; capabilities surface API errors. Remote branch deletion availability depends on platform settings. Never dismiss checks or bypass protection without explicit user approval.
