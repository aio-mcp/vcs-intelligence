# Procedure: Set Up GitHub Pages

**When to load**: when enabling, configuring or fixing a GitHub Pages site.

## Prerequisites

- Repository on GitHub; `gh` authenticated; repository admin permission for settings.
- The site content (index.html or static site build output) and desired URL/domain are known.

## Steps

1. **Inspect current state**: `vcs.github.pages.inspect` — check `enabled`, existing source/build type, recent build errors.
2. **Choose deployment model**:
   - plain static files or `/docs`: branch source (`main` + `/` or `/docs`);
   - generated site (Jekyll, Hugo, MkDocs, Vite, Next static export, etc.): GitHub Actions workflow (`build_type=workflow`).
3. **Prepare content** via CodeIntelligence edits: ensure the selected folder has `index.html`; never commit build artefacts unless that is the chosen Pages branch model; configure `.nojekyll` when needed; fix base URLs in static site config.
4. **Enable Pages**: `vcs.github.pages.configure action=enable build_type=<branch|workflow> [branch=<branch>] [path=<'/'>?]`. For workflow, also add `.github/workflows/pages.yml` with `pages: write`, `id-token: write`, `configure-pages`, `upload-pages-artifact`, deploy job (`environment: github-actions`, `deploy-pages`), commit and push/dispatch it.
5. **Custom domain (optional)**: `action=set-custom-domain cname=<host>`; guide the user to set DNS CNAME/A records and TXT verification. Then `action=enable-https` if HTTPS is not enforced.
6. **Verify**: `vcs.github.pages.inspect` → expect `pages.url`, expected `sourceBranch/sourcePath` or `buildType=workflow`, latest build `success`; for custom domain, certificate `state=approved` and `httpsEnforced=true` (may take time).
7. **Troubleshoot**: failing workflow → `vcs.github.actions.inspect` logs; failing legacy build → inspect `latestBuild.error`; 404 → wrong folder path/branch or missing index.html; request rebuild with `action=request-build` after fixing branch-based sites.

## Expected outcome

Pages enabled, site deployed from the chosen source, optional custom domain/HTTPS verified, and build status known.

## Verification

Structured `verification.verified=true` from configuration calls, followed by pages inspect showing expected source/build type and latest build state.

## Limitations

DNS propagation and TLS certificate approval are asynchronous and controlled by GitHub/DNS. Pages restrictions (private repo plans, org policies) may block enabling; report the API error rather than retrying blindly. Disabling Pages requires explicit approval and `confirm=true`.
