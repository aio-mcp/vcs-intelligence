# Procedure: Create a Commit

**When to load**: when changes are ready to be recorded in Git history.

## Prerequisites

- Working tree contains the intended changes.
- Git `user.name` and `user.email` are configured.
- You know whether the repository uses Conventional Commits or another style (`vcs.repository.inspect`).

## Steps

1. `vcs.status.inspect` — confirm branch and no unresolved conflicts. Do not commit to protected/primary branches; use a feature branch.
2. `vcs.changes.review scope=staged` (or `scope=working`) — ensure the commit will contain only intended files and no secrets/artefacts.
3. Compose the message:
   - subject <= 72 chars (ideally <= 50), imperative, no trailing period;
   - blank line then body explaining what/why (wrapped near 72 chars);
   - trailers for refs/breaking changes.
4. Validate: `vcs.commit.validate message=<message> convention=<auto|conventional|plain>`; fix all errors.
5. Create the commit:
   - if desired changes are already staged: `vcs.commit.create message=<message>`;
   - if not staged: pass explicit `paths=[...]`;
   - use `stage_all=true` only when every change belongs in the commit;
   - do not pass `no_verify=true` unless the user explicitly asks.
6. Read the result: expect `committed=true`, `verification.headChanged=true`, new commit hash. If `nothing_staged`, stage explicit paths. If `commit_failed`, fix the hook/validation error and retry.
7. Report the commit hash, subject and remaining working-tree changes.

## Expected outcome

A single, verified atomic commit containing exactly the intended changes.

## Verification

`verification.headChanged=true`; commit hash differs from parent; `status` shows expected remaining files; hooks ran.

## Limitations

Hooks may take time or modify files; handle failures rather than bypassing them. The capability does not amend, rebase or rewrite existing commits.
