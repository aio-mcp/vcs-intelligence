# Code Review with Git and CodeIntelligence

## Division of labour

- **VCS** provides change context and history: `vcs.status.inspect`, `vcs.diff.inspect`, `vcs.changes.review`, `vcs.history.inspect`.
- **CodeIntelligence** provides language understanding: `codeintelligence.symbol.search`, `codeintelligence.symbol.read`, `codeintelligence.symbol.context`, language diagnostics (`codeintelligence.<language>.diagnostics`) and project inspection.
- Request CodeIntelligence analysis through `vcs.changes.review` (`analyze=true`) or directly with the symbol/diagnostic capabilities. Do not guess language semantics from a patch.

## Review approach

1. **Understand intent**: read the PR/MR description and linked issue; compare against the actual branch diff (`vcs.diff.inspect scope=branch base=<base>`).
2. **Start from the change surface**: changed files, additions/deletions, generated files, tests and public API impact.
3. **Read surrounding code** with CodeIntelligence for changed symbols and their callers before judging correctness.
4. **Check correctness and risks**: edge cases, error handling, concurrency, security, data migrations, backwards compatibility, performance only where relevant.
5. **Check tests**: do tests cover new behaviour and failure paths? Run diagnostics/tests where feasible.
6. **Deterministic findings**: treat `vcs.changes.review` high-severity findings (possible secrets, conflict markers) as blockers; review medium/low findings with judgement.
7. **Write actionable comments**: cite file/line, explain the risk, suggest a concrete fix. Separate blocking issues from nits and questions.
8. **Re-review after updates**: confirm each finding is resolved in the latest diff; verify checks and discussion status through the vendor extension.

## Limitations

Automated diagnostics and heuristics can miss semantic or domain problems and can produce false positives. Verify findings before blocking. Platform review actions are provided by the GitHub/GitLab extension capabilities; permissions and branch protection may restrict them.
