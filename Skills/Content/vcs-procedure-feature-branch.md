# Procedure: Create and Manage a Feature Branch

**When to load**: when creating, switching, renaming or cleaning up branches outside the full task-start workflow.

## Prerequisites

- Git repository exists for the project.
- You know whether uncommitted work may be affected by switching.

## Steps

1. **Inspect**: `vcs.status.inspect` (current branch, dirty state, operations) and `vcs.branch.manage action=list` (existing and remote branches).
2. **Create**: `vcs.branch.manage action=create name=<name> [start_point=<ref>] [switch=true]`. Use `vcs.workflow.start-feature` when you also want clean-tree enforcement.
3. **Switch**: `vcs.branch.manage action=switch name=<branch>`. If it fails because of local changes, inspect status and commit or stash with approval; do not force.
4. **Rename**: `vcs.branch.manage action=rename name=<old> new_name=<new>`; if renaming the current branch, verify `currentBranch`.
5. **Clean up merged branches**: `vcs.branch.manage action=delete name=<branch>` (safe `-d`). If Git refuses because it is not merged, confirm with the user; only then call again with `force=true` and `confirm=true`.
6. **Verify** each operation from its `verification` block and re-read status when switching.

## Expected outcome

The intended branch exists, is active when requested, and obsolete merged branches are removed.

## Verification

`verification.branchExists`, `verification.onBranch`, `verification.deleted` are true for the relevant operation; `vcs.status.inspect` reflects the expected current branch.

## Limitations

Local branches only. Remote branch deletion and protection configuration require vendor extension capabilities. Never delete the currently checked-out branch.
