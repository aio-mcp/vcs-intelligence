# GitLab Security Scanning and Vulnerability Management

## Scanners in GitLab CI/CD

- **SAST**: include official templates, for example `include: - template: Security/SAST.gitlab-ci.yml` (or Jobs/SAST via CI components); language auto-detected. Reports appear in pipeline security tab and merge request widget.
- **Secret Detection**: `template: Security/Secret-Detection.gitlab-ci.yml`; scans commits/MR diffs; consider push protection/secret push protection settings where available.
- **Dependency Scanning**: `template: Security/Dependency-Scanning.gitlab-ci.yml` (or Jobs/Dependency-Scanning) for lockfiles/manifests; detects vulnerable dependencies.
- **Container Scanning**: `template: Security/Container-Scanning.gitlab-ci.yml` with `CS_IMAGE` pointing to the built image; scan after image build.
- **DAST**: `template: Security/DAST.gitlab-ci.yml` with `DAST_TARGET_URL`/site profile for running web apps.
- **License Scanning** and operational vulnerability scanning (cluster agents) are tier/feature dependent; verify availability for the project/instance.
- Pin templates/components to versions when reproducibility matters; GitLab provides versioned CI components.

## Triage and remediation

- `vcs.gitlab.security.inspect action=vulnerabilities` returns findings (title, severity, state, scanner, location, description) when the API/tier/token allows; otherwise returns `available:false` with guidance.
- Triage order: Critical/High first, then Medium/Low with exploitability and exposure considered. For each actionable finding: update dependency, patch code, fix configuration or rotate secret; validate with tests and a fresh pipeline.
- Dismiss only with documented justification and explicit user acceptance; never silently dismiss or suppress scanner rules to make badges green.
- `vcs.gitlab.security.inspect action=project-security` shows project visibility, merge safeguards and security-related settings that exist for the instance.
- Leaked secret response: revoke/rotate the credential first, then remove from repository content (history rewrite only with explicit approval), enable secret detection/push protection and add preventive controls.

## Limitations

- GitLab vulnerability APIs and dashboards vary by tier (Ultimate for full security dashboard, MR approval policies, etc.). Unavailable endpoints return structured `available:false` guidance rather than errors.
- Security policy projects, scanner profiles, vulnerability export and dependency list APIs are not wrapped; use GitLab UI/API with approval.
- Always treat scanner output and logs as potentially sensitive (may include internal URLs, package names, tokens); do not paste secrets into chat or commits.
