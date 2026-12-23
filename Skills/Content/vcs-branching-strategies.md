# Branching Strategies and Branch Management

## Choose a strategy that matches the team

- **Trunk-based / short-lived feature branches** (default recommendation): branch from `main`, keep branches alive for hours or a few days, integrate frequently behind flags if needed.
- **GitHub flow**: `main` is always releasable; every change arrives through a feature branch and pull request.
- **Git flow**: use only when the product genuinely needs parallel release and hotfix lines; it adds ceremony and merge overhead.

Existing repository conventions override generic advice. Inspect branches and default branch with `vcs.repository.inspect` and `vcs.branch.manage action=list`.

## Naming

- Use the repository's existing pattern. Otherwise prefer `<type>/<short-ticket-or-description>`, for example `feature/issue-123-token-refresh`, `fix/empty-cart-crash`.
- Use lowercase letters, digits, `/`, `-` and `_`; avoid spaces and dates that go stale.

## Operations

- **Start feature**: `vcs.workflow.start-feature` composes inspection, clean-tree checks and branch creation with verification.
- **List**: `vcs.branch.manage action=list` returns local and remote-tracking branches with upstream and ahead/behind state.
- **Create**: `action=create`, optional `start_point`, `switch` defaults true. Fails if the branch exists.
- **Switch**: `action=switch`; Git refuses if local changes would be overwritten. Commit or stash first.
- **Rename**: `action=rename` with `name` and `new_name`.
- **Delete**: `action=delete` uses safe `-d`; unmerged branches require `force=true` and `confirm=true` after explicit user approval.

## Protected and primary branches

Identify the base branch (`main`, `master`, `develop` or repository default) before starting. If it is protected, never attempt direct commits or pushes; create a feature branch and use pull/merge requests.

## Verification

After create/switch, confirm `verification.onBranch` or `verification.verified` is true and current branch matches expectations. After deletion, confirm `verification.deleted`.

## Limitations

- Remote branch deletion is a vendor operation (GitHub/GitLab extensions) or requires an explicit remote operation; `vcs.branch.manage` manages local branches only.
- Deleting a branch that contains unmerged work can lose access to commits until recovered from reflog; treat force deletion as destructive.
