# Procedure: Start a Development Task

**When to load**: at the start of any non-trivial repository change, before editing files.

## Prerequisites

- The project directory is inside a Git working tree.
- The user has stated the task and (when relevant) the base branch or ticket.

## Steps

1. Call `vcs.repository.inspect` to discover root, current branch/commit, default branch, remotes, operations in progress and conventions.
2. Call `vcs.status.inspect` (or run `vcs.workflow.start-feature`, which composes these steps). If tracked changes exist, stop and ask the user to commit/stash them or do so with their approval. Review untracked files.
3. If the current primary branch is behind the remote and the user wants a current base, call `vcs.sync action=fetch` and branch from `origin/<base>`; do not pull directly onto the primary branch if that risks unexpected merges.
4. Call `vcs.workflow.start-feature` with a validated `branch` name and optional `base`.
5. Verify the structured result: `started=true`, `verification.onNewBranch=true`, `currentBranch` equals the requested branch.
6. Record the plan and proceed to implementation using CodeIntelligence for code understanding and edits.

## Expected outcome

An isolated, clean feature branch checked out at the chosen base, with unrelated work untouched.

## Verification

`vcs.status.inspect` shows the feature branch, no in-progress operations and no unexpected staged/unstaged changes.

## Limitations

The workflow refuses dirty tracked trees rather than auto-stashing. It does not fetch automatically; fetch explicitly when a fresh remote base is needed. Protected branch rules apply at push/review time via the vendor platform.
