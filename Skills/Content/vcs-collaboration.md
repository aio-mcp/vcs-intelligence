# Collaborative Development

## Working with others

- **Stay current**: fetch often (`vcs.sync action=fetch`), understand ahead/behind before acting, and integrate the base branch before requesting review.
- **Respect shared history**: do not rebase or force-push branches that others use unless the team explicitly agrees. Prefer merge or new commits on shared branches.
- **Keep changes small**: small branches and pull requests are easier to review, test in CI and revert.
- **Communicate through artifacts**: descriptive commit messages, PR/MR descriptions, linked issues and clear review comments.
- **Never silently overwrite remote work**: if push is rejected, fetch and integrate instead of forcing.

## Working alongside other automated agents

- Check `vcs.status.inspect` and `vcs.history.inspect` for changes made since your last step; do not discard edits you did not make.
- Avoid `stage_all=true`, `checkout --force`, `reset --hard`, `clean -fd` and stash drops unless the user explicitly approves.
- Record intent in commits and report verification results so the next agent or developer can continue safely.

## Conflict and integration etiquette

Coordinate before integrating a base branch into a shared feature branch. Use `vcs.integrate` merge/rebase according to policy; resolve conflicts with `vcs.conflicts.*` and communicate tricky semantic decisions.

## Security and permissions

Minimum necessary access; never share tokens in chat or commit them. Use vendor extension capabilities for collaborators, protection and reviewer management with explicit confirmation for removals.

## Verification

Before finishing, confirm the shared branch is in the expected state (`vcs.status.inspect`), pushed and aligned with the remote, and that no unrelated user changes were modified or discarded.
