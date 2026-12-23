# GitLab Issues, Milestones, Releases, Registries and Wikis

## Issues and boards

- `vcs.gitlab.issue.manage`: `create` (title, optional description, labels, milestone_id), `list` (state opened/closed/all, limit), `view` (issue + notes), `comment` (uses `description` as note body), `close`/`reopen`, `edit` (title, description, labels, milestone_id). Mutations verified from state/ids.
- Issue templates: `.gitlab/issue_templates/*.md` (quick actions such as `/label ~bug` inside templates are supported by GitLab); default template via `.gitlab/issue_templates/default.md`. Author templates with CodeIntelligence edits and commit normally.
- Labels, milestone management and issue boards are configured via GitLab API/UI (`glab label`, `glab milestone`, project issue board endpoints). Boards provide workflow columns (Open/To Do/Doing/Closed) backed by labels/lists; document and manage through GitLab settings rather than guessing.
- Quick actions in descriptions/notes (`/assign`, `/label`, `/milestone`, `/close`, `/draft`) work natively in GitLab.

## Milestones and releases

- Milestones group issues/MRs with start/due dates; link issues via `milestone_id` argument. Closing milestones and burndown review happen in GitLab UI/milestone API.
- `vcs.gitlab.release.manage`: `list`, `view`, `create` (tag_name required, optional name/description/ref — `ref` creates the tag if missing), `update`, `delete` (confirm=true). Verify via re-read.
- Recommended release flow: verify commit and tests, create annotated tag locally (`vcs.tag.manage`), push (`vcs.sync action=push follow_tags=true`), create GitLab release with structured notes, verify release exists. Never move/delete published tags without explicit approval.

## Container and package registries

- Container Registry: images stored at `$CI_REGISTRY_IMAGE:<tag>`; CI jobs log in with `$CI_REGISTRY_USER`/`$CI_JOB_TOKEN`; tag by commit SHA and semver; clean up old tags via GitLab UI/API. Availability depends on instance/licence settings.
- Package Registry: npm, Maven, NuGet, PyPI, Composer, Generic packages publish with `$CI_JOB_TOKEN` or deploy tokens via `.gitlab-ci.yml`; document registry URLs and auth variables without committing tokens.
- Neither registry has dedicated capabilities; use CI jobs and GitLab UI/API with approval, and describe cleanup/permissions explicitly.

## Wikis, webhooks and integrations

- Project wikis: Git-backed repositories (`<project>.wiki.git`); clone and edit with normal Git workflows after enabling, or edit in GitLab UI. Wiki API access uses `glab api projects/:id/wikis`.
- Webhooks: project/group hooks send events to HTTPS endpoints with a secret token; manage in GitLab settings/API (`projects/:id/hooks`), least privilege and HTTPS only.
- Integrations: Slack, Jira, Prometheus, etc. configured per project; describe required credentials and verify through the integration's test action in GitLab. Never paste webhook secrets or tokens into chat or repository files.

## Limitations

Issue boards, milestones CRUD, wikis, registries, hooks and integrations are documented guidance + `glab`/API usage, not wrapped capabilities. Use explicit approval for destructive changes (deleting releases, closing milestones, removing hooks).
