# GitHub Pages

## Requirements

- Repository on GitHub; Pages enabled by someone with admin permission (or org policy allowing it).
- A deployable site: plain static files (HTML/CSS/JS) or a static-site generator built in CI.

## Deployment models

1. **Branch source** (`build_type=branch`): publish directly from a branch folder: `/` (root) or `/docs`. Use for plain static sites or pre-built docs. The branch/path must contain the site entry (`index.html`).
2. **GitHub Actions workflow** (`build_type=workflow`, recommended for built sites): a workflow with Pages permissions:
   - `permissions: { contents: read, pages: write, id-token: write }`, `concurrency: group: pages`,
   - `actions/configure-pages`, build, `actions/upload-pages-artifact` (path `dist`/`build`/etc.), then a deploy job (`environment: github-actions` + `actions/deploy-pages`).
   - Pages source must be set to GitHub Actions (`build_type=workflow`), then push or dispatch the workflow.

## Capabilities

- `vcs.github.pages.inspect`: enabled state, URL, build type/source, custom domain, HTTPS enforcement, certificate state, recent builds with error messages.
- `vcs.github.pages.configure`:
  - `enable` (build_type=branch with branch/path, or workflow), `configure-source` (branch/path), `set-custom-domain` (`cname`, optional `https_enforced`), `enable-https`, `request-build` (legacy builds), `disable` (requires `confirm=true`).
  - Every action verifies with a follow-up read where applicable.

## Custom domain and HTTPS

1. Configure DNS: `CNAME` record to `<owner>.github.io` for subdomains, or apex `A`/`ALIAS` records to GitHub Pages IPs; add GitHub's TXT verification record if requested.
2. `set-custom-domain` writes the domain and stores the desired HTTPS flag; then `enable-https` if needed.
3. Certificate provisioning and DNS propagation are asynchronous. Poll `pages.inspect`; `https_certificate.state` should become `approved`. `https_enforced` becomes effective after the certificate exists.

## Troubleshooting

- **404**: no index.html in the selected source folder; wrong branch/path; Pages disabled; workflow deployment not completed; DNS not propagated.
- **Build errored**: `pages.inspect` latest build `error.message`; check source branch/path and static site output; `request-build` after fixing (legacy builds only).
- **HTTPS not enforcing**: certificate not yet approved, custom domain DNS mismatch, or CNAME not matching apex; fix DNS and re-run `enable-https`.
- **Workflow deploy fails**: check `vcs.github.actions.inspect` logs; verify Pages permissions, `environment: github-actions`, artifact path and that Pages build_type is workflow.

## Limitations

Pages enablement may be restricted by organisation policies or private-repo plans; API errors are returned explicitly.
