# Procedure: Protect a GitLab Project and Branches

**When to load**: when hardening GitLab project settings, branch protection or membership.

## Prerequisites

- Maintainer/Owner access; `glab` authenticated; project known.

## Steps

1. **Inspect**: `vcs.gitlab.project.inspect` — review default branch, protected branches (with push/merge access levels and force-push flag), merge settings (`merge_method`, pipeline/discussion requirements, remove source branch, squash), members and mirroring.
2. **Agree policy**: protected default branch(es) with maintainer+ push and merge; no force pushes; require successful pipeline and resolved discussions before merge; approvals rule; remove source branch after merge; squash option consistent with history policy.
3. **Harden merge settings**: `vcs.gitlab.project.manage action=edit` with `only_allow_merge_if_pipeline_succeeds=true`, `only_allow_merge_if_all_discussions_are_resolved=true`, `remove_source_branch_after_merge=true`, chosen `merge_method` and `squash_option`.
4. **Protect branches**: `vcs.gitlab.project.manage action=protect-branch branch=<name> [push_access_level=maintainer] [merge_access_level=maintainer] [allow_force_push=false] [code_owner_approval_required=true|false]`. Verify `verification.verified=true`; protection may need to be removed and re-added to change levels (use unprotect only with explicit approval and `confirm=true`).
5. **Review members**: inspect `members.items` access levels; add with least privilege (`action=add-member name=<username> access_level=developer`); remove only with explicit user approval and `confirm=true`.
6. **Review mirroring**: confirm pull/push mirror settings and credentials handling if configured; don't enable mirroring without a clear need.
7. **Verify**: re-run `vcs.gitlab.project.inspect` and report protection, merge settings and member changes.

## Expected outcome

Protected branches and merge safeguards applied and verified; members have least-privilege roles.

## Verification

`protectedBranches` includes target branches with expected levels and `allowForcePush=false`; merge settings match; `verification.verified=true` from each mutation.

## Limitations

Group-level protections, approval rules, CODEOWNERS (`.gitlab/CODEOWNERS`) enforcement details, security policies, deployment approvals and compliance frameworks vary by tier and are configured in GitLab settings/files; never disable controls to make work easier.
