# Atomic Commits and Staging

## Principle

A commit should represent **one logical change** that could be reverted, reviewed or cherry-picked on its own without dragging unrelated work along. Each commit should leave the project buildable and tests passing when practical.

## Staging discipline

- Prefer staging explicit paths: `vcs.commit.create` with `paths=[...]`.
- Use `stage_all=true` only when every change in the working tree belongs to the commit and no untracked or generated files should be excluded.
- Use `vcs.status.inspect` to see staged versus unstaged changes, and `vcs.diff.inspect scope=staged` to inspect what will actually be committed.
- Never stage secrets, `.env` files, credentials, private keys, or build output. Add patterns to `.gitignore` with `vcs.ignore.manage` instead.

## Splitting work

Split when a change mixes:
- a refactor with a behaviour change,
- an unrelated bug fix with a feature,
- formatting churn across untouched files with real edits,
- generated files with source changes.

If staged changes contain unrelated content, unstage/restage explicitly (for example `git restore --staged <path>` if no capability covers unstaging) and explain why before touching the index. Prefer creating separate commits in a sensible order so each builds and passes tests.

## Workflow

1. Review working tree: `vcs.status.inspect`.
2. Review the candidate diff: `vcs.changes.review` or `vcs.diff.inspect`.
3. Stage relevant paths and validate the message.
4. Commit with `vcs.commit.create`. Let hooks run.
5. Verify the result: `verification.headChanged=true`, note remaining changes, and ensure no unexpected files were included.

## Limitations

- Hooks may modify files during commit; re-check status afterwards.
- Very large mechanical changes (renames, formatting) may be reasonable as a single commit only when isolated from logic changes and agreed with reviewers.
