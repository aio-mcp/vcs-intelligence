# AIO VCS Intelligence — GitHub Extension

AIO MCP plugin `aio.vcs-intelligence.github` adds GitHub platform capabilities, skills and procedures on top of [AIO VCS Intelligence](https://github.com/aio-mcp/vcs-intelligence): repository administration, branch protection, collaborators and webhooks, pull request lifecycle, GitHub Actions inspection and control, GitHub Pages setup and verification, issues, releases and security inspection.

## Install

```bash
aio-mcp install nuget:AioMcp.Plugins.VcsIntelligence.GitHub --grant --trust
```

The extension requires the core plugin and declares `aio.vcs-intelligence` as a required dependency:

```bash
aio-mcp install nuget:AioMcp.Plugins.VcsIntelligence --grant --trust
```

## Requirements

- GitHub CLI (`gh`) installed and authenticated (`gh auth login` or `GH_TOKEN`/`GITHUB_TOKEN`) for live API operations; check with `vcs.github.auth.status`.
- Repository admin permission for branch protection, collaborators, webhooks and Pages configuration.
- See the root [README](https://github.com/aio-mcp/vcs-intelligence) for capabilities, skills, safety gates and limitations.
