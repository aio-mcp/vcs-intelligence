# Commit Message Conventions

## Structure

```
<subject: imperative summary, ideally <= 50 and never > 72 chars>

<body: explain what changed and why, wrapped near 72 chars>

<trailers: Refs: #123, Co-authored-by: ..., BREAKING CHANGE: ...>
```

- Leave line 2 blank whenever a body exists.
- Use imperative mood: "add retry handling", not "added" or "adds".
- Omit the trailing period from the subject.
- Keep one logical change per commit; details of motivation and impact belong in the body.
- Reference issues in trailers (for example `Refs: #42`, `Closes: #42`) rather than cramming them into the subject unless the repository does so.

## Conventional Commits

When the repository uses Conventional Commits:

```
<type>(<optional scope>)!: <description>
```

Common types: `feat`, `fix`, `docs`, `style`, `refactor`, `perf`, `test`, `build`, `ci`, `chore`, `revert`.
Use `!` or a `BREAKING CHANGE:` footer for incompatible changes. Validate with `vcs.commit.validate` (`convention=conventional` to require it, `auto` to validate only when the subject matches the pattern).

## Respect the repository

Check `vcs.repository.inspect` -> `conventions.commitMessage` for detected style, recent subjects and commitlint/config files. Existing project conventions override this guide. When `style` is `plain`, do not force Conventional Commits on the user unless they ask.

## Before writing a message

1. Inspect the staged diff and stats (`vcs.diff.inspect scope=staged`).
2. Summarise the user-visible or architectural effect, not the file-by-file mechanics.
3. Mention migration, breaking changes, testing notes or follow-ups in the body.
4. Validate the message, then commit.

## Failure handling

`vcs.commit.create` rejects invalid messages with `commit_message_invalid`. Read the validation errors, revise the message, and retry; do not bypass validation by changing hook settings.
