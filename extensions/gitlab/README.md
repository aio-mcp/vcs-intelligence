# AIO VCS Intelligence — GitLab Extension

AIO MCP plugin `aio.vcs-intelligence.gitlab` adds GitLab platform capabilities, skills and procedures on top of [AIO VCS Intelligence](https://github.com/aio-mcp/vcs-intelligence): project administration, protected branches, members and mirroring, merge request lifecycle, CI/CD pipeline inspection/lint/control, issues, releases and security inspection.

## Install

```bash
aio-mcp install nuget:AioMcp.Plugins.VcsIntelligence.GitLab --grant --trust
```

The extension requires the core plugin and declares `aio.vcs-intelligence` as a required dependency:

```bash
aio-mcp install nuget:AioMcp.Plugins.VcsIntelligence --grant --trust
```

## Requirements

- GitLab CLI (`glab`) installed and authenticated (`glab auth login` or `GITLAB_TOKEN`/`GL_TOKEN`) for live API operations; check with `vcs.gitlab.auth.status`. Set `VCS_GITLAB_HOST` for self-managed instances.
- Maintainer/Owner permission for protected branches, members, settings and mirroring.
- See the root [README](https://github.com/aio-mcp/vcs-intelligence) for capabilities, skills, safety gates and limitations.
