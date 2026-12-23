# Procedure: Synchronise with a Remote Branch

**When to load**: before starting from a fresh base, after remote changes, or when pushing local work.

## Prerequisites

- A remote is configured (`vcs.remote.manage action=list`).
- Credentials (token/SSH agent/credential helper) are available; capabilities never prompt interactively.

## Steps

1. `vcs.status.inspect` — confirm branch, upstream, ahead/behind and no in-progress operation.
2. `vcs.sync action=fetch` (prune defaults true) — review `updates` and new ahead/behind counts. Fetch is always safe.
3. Decide integration when behind:
   - clean feature branch and team prefers linear history: `vcs.sync action=pull strategy=ff-only` or `vcs.integrate action=rebase ref=origin/<base>`;
   - merge policy: `vcs.integrate action=merge ref=origin/<base>` (optionally `no_ff=true`).
   - Never pull with a merge or rebase strategy into unrelated dirty changes; stash/commit first.
4. If the result has `outcome=conflicts`: follow `vcs-procedure-resolve-conflicts`, then continue or abort.
5. Push: `vcs.sync action=push` (push `--set-upstream` default when needed). If rejected with non-fast-forward, return to step 2 and integrate; never force push without explicit approval.
6. Force-with-lease only when the user explicitly approves rewriting the remote branch: `vcs.sync action=push force_with_lease=true confirm=true`. Never use plain force.
7. Verify result fields: `completed=true`, `status.operationsInProgress=[]`, `verification.remoteContainsHead=true` for push, and use `follow_tags=true` when publishing annotated tags.

## Expected outcome

Local branch integrated with remote changes and pushed; tracking state aligned.

## Verification

`vcs.status.inspect` shows expected ahead/behind and clean operation state; fetch again if unsure whether remote changed during the operation.

## Limitations

Network timeouts and auth failures are reported as structured failures (`fetch_failed`, `pull_failed`, `push_failed`). Rebase/merge conflicts require the conflict procedure.
