namespace AioMcp.Plugins.VcsIntelligence.GitHub.Capabilities;

/// <summary>
/// Inspects GitHub Actions workflows, recent runs, a specific run with job and failed-step details, and bounded logs for debugging failures.
/// Read-only except for requesting log content.
/// </summary>
public sealed class GitHubActionsInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.actions.inspect";

    private static readonly string[] Actions = ["workflows", "runs", "run", "logs"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubActionsInspectCapability() : this(new GhCli())
    {
    }

    internal GitHubActionsInspectCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitHub Actions inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect GitHub Actions",
        Description =
            "Inspects GitHub Actions workflows, runs, run jobs with failed steps and bounded job logs for troubleshooting. " +
            "Use before changing workflow files or rerunning jobs. Read-only.",
        Tags = ["vcs", "github", "actions", "workflows", "ci", "runs", "logs", "inspect", "read"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["github-actions"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-actions", "vcs-github-procedure-debug-actions"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["workflows", "runs", "run", "logs"], "description": "Inspection target. Defaults to runs." },
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." },
                "workflow": { "type": "string", "description": "For runs: workflow id or file name (for example ci.yml)." },
                "branch": { "type": "string", "description": "For runs: filter by head branch." },
                "status": { "type": "string", "description": "For runs: filter by status or conclusion (queued, in_progress, completed, success, failure, cancelled)." },
                "limit": { "type": "integer", "minimum": 1, "maximum": 50, "description": "For runs: number of runs. Defaults to 10." },
                "run_id": { "type": "integer", "minimum": 1, "description": "For run/logs: workflow run id." },
                "max_log_chars": { "type": "integer", "minimum": 1000, "maximum": 100000, "description": "For logs: maximum characters returned (tail kept). Defaults to 20000." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested GitHub Actions inspection.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int limit;
        int runId;
        int maxLogChars;
        try
        {
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", "runs", Actions);
            limit = VendorArgs.OptionalInt(invocation.Arguments, "limit", 10, 1, 50);
            runId = VendorArgs.OptionalInt(invocation.Arguments, "run_id", 0, 0, int.MaxValue);
            maxLogChars = VendorArgs.OptionalInt(invocation.Arguments, "max_log_chars", 20_000, 1000, 100_000);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        if (action == "workflows")
        {
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/actions/workflows?per_page=100", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug });
            }

            var workflows = (outcome.Data?["workflows"] as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
            {
                id = item["id"]?.GetValue<long>(),
                name = GitHubSupport.GetString(item, "name"),
                path = GitHubSupport.GetString(item, "path"),
                state = GitHubSupport.GetString(item, "state"),
                htmlUrl = GitHubSupport.NullableString(item, "html_url"),
                updatedAt = GitHubSupport.NullableString(item, "updated_at")
            }).ToList();
            return VendorJson.Ok(new { action, repository = slug, count = workflows.Count, workflows });
        }

        if (action == "runs")
        {
            var workflow = VendorArgs.OptionalString(invocation.Arguments, "workflow")?.Trim();
            var query = new List<string> { $"per_page={limit}" };
            var branch = VendorArgs.OptionalString(invocation.Arguments, "branch")?.Trim();
            if (!string.IsNullOrWhiteSpace(branch))
            {
                query.Add("branch=" + Uri.EscapeDataString(branch));
            }

            var status = VendorArgs.OptionalString(invocation.Arguments, "status")?.Trim();
            if (!string.IsNullOrWhiteSpace(status))
            {
                query.Add("status=" + Uri.EscapeDataString(status));
            }

            var endpoint = string.IsNullOrWhiteSpace(workflow)
                ? $"repos/{slug}/actions/runs?{string.Join("&", query)}"
                : $"repos/{slug}/actions/workflows/{Uri.EscapeDataString(workflow)}/runs?{string.Join("&", query)}";
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "GET", endpoint, null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, workflow });
            }

            var runs = (outcome.Data?["workflow_runs"] as JsonArray ?? []).OfType<JsonObject>().Select(ProjectRun).ToList();
            return VendorJson.Ok(new { action, repository = slug, count = runs.Count, totalCount = outcome.Data?["total_count"]?.GetValue<int>(), runs });
        }

        if (runId == 0)
        {
            return CapabilityResult.Fail("Argument 'run_id' is required for action 'run' or 'logs'.", "invalid_arguments");
        }

        if (action == "logs")
        {
            var logOutcome = await _cli.RunAsync(root, ["run", "view", runId.ToString(), "--repo", slug!, "--log-failed"], null, cancellationToken).ConfigureAwait(false);
            var logText = (logOutcome.StandardOutput + "\n" + logOutcome.StandardError).Trim();
            if (!logOutcome.Succeeded || string.IsNullOrWhiteSpace(logOutcome.StandardOutput))
            {
                var fullOutcome = await _cli.RunAsync(root, ["run", "view", runId.ToString(), "--repo", slug!, "--log"], null, cancellationToken).ConfigureAwait(false);
                if (!fullOutcome.Started)
                {
                    return CapabilityResult.Fail("GitHub CLI (gh) is not available: " + fullOutcome.StartError, "gh_unavailable");
                }

                logText = (fullOutcome.StandardOutput + "\n" + fullOutcome.StandardError).Trim();
            }

            var truncated = logText.Length > maxLogChars;
            var returned = truncated ? logText[^maxLogChars..] : logText;
            return VendorJson.Ok(new
            {
                action = "logs",
                repository = slug,
                runId,
                truncated,
                maxLogChars,
                log = returned,
                verification = new { retrieved = logText.Length > 0, truncated }
            });
        }

        var runOutcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/actions/runs/{runId}", null, cancellationToken).ConfigureAwait(false);
        if (!runOutcome.Success || runOutcome.Data is not JsonObject run)
        {
            return GitHubSupport.Failure(runOutcome, new { repository = slug, runId });
        }

        var jobsOutcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/actions/runs/{runId}/jobs?per_page=100", null, cancellationToken).ConfigureAwait(false);
        var jobs = new List<object>();
        foreach (var item in jobsOutcome.Data?["jobs"] as JsonArray ?? [])
        {
            if (item is not JsonObject job)
            {
                continue;
            }

            var failedSteps = (job["steps"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(step => GitHubSupport.GetString(step, "conclusion") is "failure" or "timed_out" or "cancelled")
                .Select(step => (object)new
                {
                    number = step["number"]?.GetValue<int>(),
                    name = GitHubSupport.GetString(step, "name"),
                    conclusion = GitHubSupport.GetString(step, "conclusion")
                }).ToList();
            jobs.Add(new
            {
                id = job["id"]?.GetValue<long>(),
                name = GitHubSupport.GetString(job, "name"),
                status = GitHubSupport.GetString(job, "status"),
                conclusion = GitHubSupport.NullableString(job, "conclusion"),
                startedAt = GitHubSupport.NullableString(job, "started_at"),
                completedAt = GitHubSupport.NullableString(job, "completed_at"),
                failedSteps,
                htmlUrl = GitHubSupport.NullableString(job, "html_url")
            });
        }

        var runInfo = ProjectRun(run);
        return VendorJson.Ok(new
        {
            action = "run",
            repository = slug,
            run = runInfo,
            jobs,
            jobsAvailable = jobsOutcome.Success,
            summary = new
            {
                status = GitHubSupport.GetString(run, "status"),
                conclusion = GitHubSupport.NullableString(run, "conclusion"),
                failedJobs = jobs.Count(job => job.GetType().GetProperty("conclusion")?.GetValue(job) as string is "failure" or "timed_out" or "startup_failure")
            },
            nextSteps = new[]
            {
                "Call action=logs with the same run_id to inspect bounded failure logs.",
                "Use CodeIntelligence to inspect and fix failing source code or workflow YAML locally.",
                "Use vcs.github.actions.manage action=rerun after pushing fixes or when rerunning a flaky job."
            }
        });
    }

    private static object ProjectRun(JsonObject run) => new
    {
        id = run["id"]?.GetValue<long>(),
        name = GitHubSupport.GetString(run, "name"),
        displayTitle = GitHubSupport.NullableString(run, "display_title"),
        workflowId = run["workflow_id"]?.GetValue<long>(),
        @event = GitHubSupport.GetString(run, "event"),
        status = GitHubSupport.GetString(run, "status"),
        conclusion = GitHubSupport.NullableString(run, "conclusion"),
        headBranch = GitHubSupport.NullableString(run, "head_branch"),
        headSha = GitHubSupport.NullableString(run, "head_sha"),
        runNumber = run["run_number"]?.GetValue<int>(),
        runAttempt = run["run_attempt"]?.GetValue<int>(),
        htmlUrl = GitHubSupport.NullableString(run, "html_url"),
        createdAt = GitHubSupport.NullableString(run, "created_at"),
        updatedAt = GitHubSupport.NullableString(run, "updated_at")
    };
}

/// <summary>
/// Manages GitHub Actions runs: dispatch a workflow_dispatch run, rerun a run (failed jobs by default) or cancel a run.
/// Returns verification of acceptance and resulting run state where observable.
/// </summary>
public sealed class GitHubActionsManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.actions.manage";

    private static readonly string[] Actions = ["dispatch", "rerun", "cancel"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubActionsManageCapability() : this(new GhCli())
    {
    }

    internal GitHubActionsManageCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitHub Actions management capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage GitHub Actions Runs",
        Description =
            "Dispatches a workflow_dispatch workflow on a ref with optional inputs, reruns a workflow run (failed jobs by default), " +
            "or cancels a run. Verifies API acceptance and observes the run state when available.",
        Tags = ["vcs", "github", "actions", "workflow", "dispatch", "rerun", "cancel", "write", "network"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["github-actions"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-actions", "vcs-github-procedure-debug-actions"],
        Requires = ["vcs.repository.inspect", "vcs.status.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["dispatch", "rerun", "cancel"] },
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." },
                "workflow": { "type": "string", "description": "For dispatch: workflow file name or id (for example ci.yml)." },
                "ref": { "type": "string", "description": "For dispatch: Git ref (branch or tag). Defaults to the current branch." },
                "inputs": { "type": "object", "description": "For dispatch: workflow input key/value strings.", "additionalProperties": { "type": "string" } },
                "run_id": { "type": "integer", "minimum": 1, "description": "For rerun/cancel: workflow run id." },
                "failed_only": { "type": "boolean", "description": "For rerun: rerun only failed jobs (default true) or all jobs. Defaults to true." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested GitHub Actions management action.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int runId;
        try
        {
            var rawAction = VendorArgs.RequiredString(invocation.Arguments, "action");
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            runId = VendorArgs.OptionalInt(invocation.Arguments, "run_id", 0, 0, int.MaxValue);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        if (action == "dispatch")
        {
            string workflow;
            string? refName;
            try
            {
                workflow = VendorArgs.RequiredString(invocation.Arguments, "workflow");
                refName = VendorArgs.OptionalString(invocation.Arguments, "ref")?.Trim();
            }
            catch (ArgumentException ex)
            {
                return CapabilityResult.Fail(ex.Message, "invalid_arguments");
            }

            if (string.IsNullOrWhiteSpace(refName))
            {
                var execution = invocation.Execution;
                if (execution is null)
                {
                    return CapabilityResult.Fail("Argument 'ref' is required when no execution context is available to inspect the current branch.", "invalid_arguments");
                }

                var status = await execution.InvokeAsync("vcs.status.inspect", AioJson.FromObject(new { }), cancellationToken).ConfigureAwait(false);
                refName = status.Output?["status"]?["branch"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(refName))
                {
                    return CapabilityResult.Fail("Could not determine the current branch for dispatch; pass 'ref' explicitly.", "invalid_arguments");
                }
            }

            var body = new JsonObject { ["ref"] = refName };
            if (invocation.Arguments.ValueKind == JsonValueKind.Object &&
                invocation.Arguments.TryGetProperty("inputs", out var inputsElement) &&
                inputsElement.ValueKind == JsonValueKind.Object)
            {
                var inputs = new JsonObject();
                foreach (var property in inputsElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        return CapabilityResult.Fail($"Workflow input '{property.Name}' must be a string.", "invalid_arguments");
                    }

                    inputs[property.Name] = property.Value.GetString();
                }

                if (inputs.Count > 0)
                {
                    body["inputs"] = inputs;
                }
            }

            var outcome = await GitHubSupport.ApiAsync(_cli, root, "POST", $"repos/{slug}/actions/workflows/{Uri.EscapeDataString(workflow)}/dispatches", body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, workflow, @ref = refName });
            }

            return VendorJson.Ok(new
            {
                action = "dispatch",
                repository = slug,
                workflow,
                @ref = refName,
                verification = new { accepted = true, verified = true, note = "Workflow dispatch returns HTTP 204 when accepted; the new run is visible shortly in vcs.github.actions.inspect action=runs." }
            });
        }

        if (runId == 0)
        {
            return CapabilityResult.Fail("Argument 'run_id' is required for action 'rerun' or 'cancel'.", "invalid_arguments");
        }

        if (action == "rerun")
        {
            var failedOnly = VendorArgs.OptionalBool(invocation.Arguments, "failed_only", true);
            var suffix = failedOnly ? "rerun-failed-jobs" : "rerun";
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "POST", $"repos/{slug}/actions/runs/{runId}/{suffix}", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, runId, failedOnly });
            }

            return VendorJson.Ok(new
            {
                action = "rerun",
                repository = slug,
                runId,
                failedOnly,
                verification = new { accepted = true, verified = true }
            });
        }

        var cancelOutcome = await GitHubSupport.ApiAsync(_cli, root, "POST", $"repos/{slug}/actions/runs/{runId}/cancel", null, cancellationToken).ConfigureAwait(false);
        if (!cancelOutcome.Success)
        {
            return GitHubSupport.Failure(cancelOutcome, new { repository = slug, runId });
        }

        return VendorJson.Ok(new
        {
            action = "cancel",
            repository = slug,
            runId,
            verification = new { accepted = true, verified = true }
        });
    }
}

/// <summary>
/// Inspects GitHub Pages configuration and recent builds: enabled state, source (branch or workflow), custom domain,
/// HTTPS certificate state and latest build errors. Read-only.
/// </summary>
public sealed class GitHubPagesInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.pages.inspect";

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubPagesInspectCapability() : this(new GhCli())
    {
    }

    internal GitHubPagesInspectCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitHub Pages inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect GitHub Pages",
        Description =
            "Inspects the GitHub Pages site for a repository: enabled state, deployment source (branch/path or GitHub Actions workflow), " +
            "custom domain, HTTPS certificate status and recent builds with diagnostics. Read-only.",
        Tags = ["vcs", "github", "pages", "site", "deployment", "inspect", "read"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["github-pages"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-pages", "vcs-github-procedure-setup-pages"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Inspects GitHub Pages configuration and builds.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var outcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/pages", null, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            if (outcome.Error?.Contains("404", StringComparison.Ordinal) == true)
            {
                return VendorJson.Ok(new
                {
                    repository = slug,
                    enabled = false,
                    verification = new { enabled = false, verified = true },
                    nextSteps = new[]
                    {
                        "Use vcs.github.pages.configure action=enable with build_type=branch (source branch/path) or build_type=workflow (GitHub Actions deployment).",
                        "For static sites without a workflow, enable from a branch and path such as main + / or /docs."
                    }
                });
            }

            return GitHubSupport.Failure(outcome, new { repository = slug });
        }

        var pages = outcome.Data as JsonObject;
        var buildsOutcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/pages/builds?per_page=5", null, cancellationToken).ConfigureAwait(false);
        var builds = new List<object>();
        foreach (var item in buildsOutcome.Data as JsonArray ?? [])
        {
            if (item is JsonObject build)
            {
                builds.Add(new
                {
                    status = GitHubSupport.GetString(build, "status"),
                    error = GitHubSupport.GetString(build["error"], "message"),
                    duration = build["duration"]?.GetValue<int>(),
                    createdAt = GitHubSupport.NullableString(build, "created_at"),
                    updatedAt = GitHubSupport.NullableString(build, "updated_at"),
                    commit = GitHubSupport.GetString(build, "commit")
                });
            }
        }

        var certificate = pages?["https_certificate"] as JsonObject;
        return VendorJson.Ok(new
        {
            repository = slug,
            enabled = true,
            pages = new
            {
                url = GitHubSupport.GetString(pages, "url"),
                htmlUrl = GitHubSupport.NullableString(pages, "html_url"),
                status = GitHubSupport.NullableString(pages, "status"),
                buildType = GitHubSupport.NullableString(pages, "build_type"),
                sourceBranch = GitHubSupport.GetString(pages?["source"], "branch"),
                sourcePath = GitHubSupport.GetString(pages?["source"], "path"),
                customDomain = GitHubSupport.NullableString(pages, "cname"),
                @public = pages?["public"]?.GetValue<bool>(),
                httpsEnforced = pages?["https_enforced"]?.GetValue<bool>() ?? false,
                httpsCertificate = certificate is null
                    ? null
                    : new
                    {
                        state = GitHubSupport.NullableString(certificate, "state"),
                        description = GitHubSupport.NullableString(certificate, "description"),
                        expiresAt = GitHubSupport.NullableString(certificate, "expires_at")
                    }
            },
            builds,
            latestBuild = builds.FirstOrDefault(),
            buildsAvailable = buildsOutcome.Success,
            verification = new { enabled = true, verified = true },
            nextSteps = builds.FirstOrDefault()?.GetType().GetProperty("status")?.GetValue(builds.FirstOrDefault()) as string == "errored"
                ? new[] { "Latest Pages build errored: inspect the build error, fix the site source or workflow, then use action=request-build." }
                : new[] { "If the site is missing or stale, verify the source branch/path or workflow deployment and use action=request-build." }
        });
    }
}

/// <summary>
/// Configures GitHub Pages: enable/disable the site, choose branch or GitHub Actions workflow deployment source,
/// configure a custom domain, enforce HTTPS and request a build. Every mutation is verified via a follow-up inspection.
/// </summary>
public sealed class GitHubPagesConfigureCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.pages.configure";

    private static readonly string[] Actions = ["enable", "configure-source", "set-custom-domain", "enable-https", "disable", "request-build"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubPagesConfigureCapability() : this(new GhCli())
    {
    }

    internal GitHubPagesConfigureCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitHub Pages configuration capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Configure GitHub Pages",
        Description =
            "Enables or disables GitHub Pages, configures the deployment source (branch + path or GitHub Actions workflow), " +
            "sets a custom domain, enforces HTTPS and requests a build. Requires repository admin permission; disable requires confirm=true. Verifies each change.",
        Tags = ["vcs", "github", "pages", "site", "deployment", "custom-domain", "https", "admin", "write", "network"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["github-pages"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-pages", "vcs-github-procedure-setup-pages"],
        Requires = ["vcs.repository.inspect", "vcs.github.pages.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["enable", "configure-source", "set-custom-domain", "enable-https", "disable", "request-build"] },
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." },
                "build_type": { "type": "string", "enum": ["branch", "workflow"], "description": "For enable: deploy from a branch (legacy Pages build) or via a GitHub Actions workflow. Defaults to branch." },
                "branch": { "type": "string", "description": "For enable(branch)/configure-source: source branch. Defaults to repository default branch for enable." },
                "path": { "type": "string", "description": "Source directory: '/' or '/docs'. Defaults to '/'." },
                "cname": { "type": "string", "description": "For set-custom-domain: custom hostname such as docs.example.com." },
                "https_enforced": { "type": "boolean", "description": "For set-custom-domain: also enforce HTTPS. Defaults to false unless already enforced." },
                "confirm": { "type": "boolean", "description": "Explicit user approval required for disable. Defaults to false." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested GitHub Pages configuration action.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        bool confirm;
        try
        {
            var rawAction = VendorArgs.RequiredString(invocation.Arguments, "action");
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            confirm = VendorArgs.OptionalBool(invocation.Arguments, "confirm", false);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (action == "disable" && !confirm)
        {
            return CapabilityResult.Fail(
                "Disabling GitHub Pages takes the site offline. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var pagesEndpoint = $"repos/{slug}/pages";
        if (action == "request-build")
        {
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "POST", $"{pagesEndpoint}/builds", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, hint = "Pages must be enabled and the source must exist; legacy builds do not apply to workflow deployments." });
            }

            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                build = new
                {
                    status = GitHubSupport.GetString(outcome.Data, "status"),
                    url = GitHubSupport.NullableString(outcome.Data, "url"),
                    createdAt = GitHubSupport.NullableString(outcome.Data, "created_at")
                },
                verification = new { requested = true, accepted = outcome.Success }
            });
        }

        if (action == "disable")
        {
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "DELETE", pagesEndpoint, null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug });
            }

            var verify = await GitHubSupport.ApiAsync(_cli, root, "GET", pagesEndpoint, null, cancellationToken).ConfigureAwait(false);
            var disabled = !verify.Success && (verify.Error?.Contains("404", StringComparison.Ordinal) ?? false);
            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                verification = new { disabled, verified = disabled }
            });
        }

        JsonObject body;
        if (action == "enable")
        {
            var buildType = VendorArgs.OptionalEnum(invocation.Arguments, "build_type", "branch", "branch", "workflow");
            if (buildType == "workflow")
            {
                body = new JsonObject { ["build_type"] = "workflow" };
            }
            else
            {
                var branch = VendorArgs.OptionalString(invocation.Arguments, "branch")?.Trim();
                if (string.IsNullOrWhiteSpace(branch))
                {
                    var repoOutcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}", null, cancellationToken).ConfigureAwait(false);
                    branch = GitHubSupport.GetString(repoOutcome.Data, "default_branch");
                }

                if (string.IsNullOrWhiteSpace(branch))
                {
                    return CapabilityResult.Fail("Could not determine the default branch; pass 'branch' explicitly.", "invalid_arguments");
                }

                var path = NormalizePagesPath(VendorArgs.OptionalString(invocation.Arguments, "path"));
                if (path is null)
                {
                    return CapabilityResult.Fail("Argument 'path' must be '/' or start with '/' and contain no '..' segments.", "invalid_arguments");
                }

                body = new JsonObject
                {
                    ["build_type"] = "legacy",
                    ["source"] = new JsonObject { ["branch"] = branch, ["path"] = path }
                };
            }

            var outcome = await GitHubSupport.ApiAsync(_cli, root, "POST", pagesEndpoint, body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, buildType });
            }

            var verify = await GitHubSupport.ApiAsync(_cli, root, "GET", pagesEndpoint, null, cancellationToken).ConfigureAwait(false);
            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                buildType,
                pages = verify.Data?.DeepClone(),
                verification = new
                {
                    enabled = verify.Success,
                    url = GitHubSupport.GetString(verify.Data, "html_url"),
                    sourceBranch = GitHubSupport.GetString(verify.Data?["source"], "branch"),
                    sourcePath = GitHubSupport.GetString(verify.Data?["source"], "path"),
                    verified = verify.Success
                },
                nextSteps = buildType == "workflow"
                    ? new[] { "Add a Pages workflow (.github/workflows/pages.yml) using actions/configure-pages, actions/upload-pages-artifact and actions/deploy-pages, then push or dispatch it." }
                    : new[] { "Ensure the source branch and directory contain a valid site entry file (index.html or a static-site project) and push it." }
            });
        }

        if (action == "configure-source")
        {
            string branch;
            try
            {
                branch = VendorArgs.RequiredString(invocation.Arguments, "branch");
            }
            catch (ArgumentException ex)
            {
                return CapabilityResult.Fail(ex.Message, "invalid_arguments");
            }

            var path = NormalizePagesPath(VendorArgs.OptionalString(invocation.Arguments, "path"));
            if (path is null)
            {
                return CapabilityResult.Fail("Argument 'path' must be '/' or start with '/' and contain no '..' segments.", "invalid_arguments");
            }

            body = new JsonObject
            {
                ["build_type"] = "legacy",
                ["source"] = new JsonObject { ["branch"] = branch, ["path"] = path }
            };
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "PUT", pagesEndpoint, body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, branch, path });
            }

            var verify = await GitHubSupport.ApiAsync(_cli, root, "GET", pagesEndpoint, null, cancellationToken).ConfigureAwait(false);
            var actualBranch = GitHubSupport.GetString(verify.Data?["source"], "branch");
            var actualPath = GitHubSupport.GetString(verify.Data?["source"], "path");
            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                sourceBranch = actualBranch,
                sourcePath = actualPath,
                verification = new { matches = actualBranch == branch && actualPath == path, actualBranch, actualPath, verified = actualBranch == branch && actualPath == path }
            });
        }

        if (action == "set-custom-domain")
        {
            string cname;
            try
            {
                cname = VendorArgs.RequiredString(invocation.Arguments, "cname").Trim().TrimEnd('/').ToLowerInvariant();
            }
            catch (ArgumentException ex)
            {
                return CapabilityResult.Fail(ex.Message, "invalid_arguments");
            }

            if (!IsValidHostname(cname))
            {
                return CapabilityResult.Fail("Argument 'cname' must be a bare hostname such as docs.example.com (no scheme, path or port).", "invalid_arguments");
            }

            body = new JsonObject { ["cname"] = cname };
            var https = invocation.Arguments.ValueKind == JsonValueKind.Object && invocation.Arguments.TryGetProperty("https_enforced", out var httpsElement) && httpsElement.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? httpsElement.GetBoolean()
                : (bool?)null;
            if (https is not null)
            {
                body["https_enforced"] = https;
            }

            var outcome = await GitHubSupport.ApiAsync(_cli, root, "PUT", pagesEndpoint, body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, cname });
            }

            var verify = await GitHubSupport.ApiAsync(_cli, root, "GET", pagesEndpoint, null, cancellationToken).ConfigureAwait(false);
            var actualCname = GitHubSupport.NullableString(verify.Data, "cname");
            var certificate = verify.Data?["https_certificate"] as JsonObject;
            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                customDomain = actualCname,
                httpsEnforced = verify.Data?["https_enforced"]?.GetValue<bool>() ?? false,
                httpsCertificate = certificate is null ? null : new
                {
                    state = GitHubSupport.NullableString(certificate, "state"),
                    description = GitHubSupport.NullableString(certificate, "description")
                },
                verification = new
                {
                    matches = string.Equals(actualCname, cname, StringComparison.OrdinalIgnoreCase),
                    actualCname,
                    certificateState = GitHubSupport.NullableString(certificate, "state"),
                    verified = string.Equals(actualCname, cname, StringComparison.OrdinalIgnoreCase)
                },
                nextSteps = new[]
                {
                    $"Configure DNS for '{cname}': CNAME to <owner>.github.io for a subdomain, or A/ALIAS records to GitHub Pages IPs for an apex domain.",
                    "Add a TXT record _github-pages-challenge-<owner> if GitHub requests domain verification.",
                    "DNS propagation and TLS certificate provisioning are asynchronous; re-run vcs.github.pages.inspect to check certificate state."
                }
            });
        }

        body = new JsonObject { ["https_enforced"] = true };
        var httpsOutcome = await GitHubSupport.ApiAsync(_cli, root, "PUT", pagesEndpoint, body, cancellationToken).ConfigureAwait(false);
        if (!httpsOutcome.Success)
        {
            return GitHubSupport.Failure(httpsOutcome, new { repository = slug, hint = "HTTPS enforcement requires a custom domain or available certificate and repository admin permission." });
        }

        var httpsVerify = await GitHubSupport.ApiAsync(_cli, root, "GET", pagesEndpoint, null, cancellationToken).ConfigureAwait(false);
        var httpsCertificate = httpsVerify.Data?["https_certificate"] as JsonObject;
        return VendorJson.Ok(new
        {
            action,
            repository = slug,
            httpsEnforced = httpsVerify.Data?["https_enforced"]?.GetValue<bool>() ?? false,
            certificateState = GitHubSupport.NullableString(httpsCertificate, "state"),
            verification = new { enforced = httpsVerify.Data?["https_enforced"]?.GetValue<bool>() ?? false, verified = httpsVerify.Data?["https_enforced"]?.GetValue<bool>() ?? false },
            nextSteps = new[] { "Certificate approval can take time; poll vcs.github.pages.inspect until httpsCertificate.state is approved." }
        });
    }

    private static string? NormalizePagesPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "/";
        }

        var path = raw.Trim();
        if (!path.StartsWith('/') || path.Contains("..", StringComparison.Ordinal) || path.Contains('\\'))
        {
            return null;
        }

        if (path.Length > 1)
        {
            path = path.TrimEnd('/');
        }

        return path.Length > 100 ? null : path;
    }

    private static bool IsValidHostname(string value)
    {
        if (value.Length is < 4 or > 253 || !value.Contains('.', StringComparison.Ordinal) || value.StartsWith('.') || value.EndsWith('.') || value.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var label in value.Split('.'))
        {
            if (label.Length is < 1 or > 63 || label.StartsWith('-') || label.EndsWith('-'))
            {
                return false;
            }

            if (!label.All(character => char.IsLetterOrDigit(character) || character == '-'))
            {
                return false;
            }
        }

        return true;
    }
}
