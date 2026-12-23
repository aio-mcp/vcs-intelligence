namespace AioMcp.Plugins.VcsIntelligence.GitLab.Capabilities;

/// <summary>
/// Inspects GitLab CI/CD: latest or specific pipeline status, recent pipelines, pipeline jobs, job trace logs and
/// .gitlab-ci.yml lint results. Read-only except for reading logs and remote lint validation.
/// </summary>
public sealed class GitLabPipelineInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.pipeline.inspect";

    private static readonly string[] Actions = ["status", "list", "jobs", "log", "lint"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabPipelineInspectCapability() : this(new GlabCli())
    {
    }

    internal GitLabPipelineInspectCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitLab pipeline inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect GitLab Pipelines and CI Config",
        Description =
            "Returns pipeline status/list, jobs with failure reasons, bounded job trace logs and remote lint results for .gitlab-ci.yml. " +
            "Use before changing CI configuration or rerunning jobs.",
        Tags = ["vcs", "gitlab", "ci-cd", "pipeline", "jobs", "logs", "lint", "inspect", "read"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["gitlab-ci"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-ci-cd", "vcs-gitlab-procedure-debug-pipeline"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["status", "list", "jobs", "log", "lint"], "description": "Inspection target. Defaults to status." },
                "project": { "type": "string", "description": "Optional group/project; resolved from Git remotes when omitted." },
                "pipeline_id": { "type": "integer", "minimum": 1, "description": "Pipeline id for status/jobs." },
                "job_id": { "type": "integer", "minimum": 1, "description": "Job id for log." },
                "limit": { "type": "integer", "minimum": 1, "maximum": 50, "description": "For list: maximum pipelines. Defaults to 10." },
                "status": { "type": "string", "description": "For list: pipeline status filter (success, failed, running, pending, canceled, skipped)." },
                "max_log_chars": { "type": "integer", "minimum": 1000, "maximum": 100000, "description": "For log: maximum trace characters returned (tail kept). Defaults to 20000." },
                "content": { "type": "string", "description": "For lint: CI YAML content to validate. Defaults to reading .gitlab-ci.yml from the project root." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested pipeline or CI inspection.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int pipelineId;
        int jobId;
        int limit;
        int maxLogChars;
        try
        {
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", "status", Actions);
            pipelineId = VendorArgs.OptionalInt(invocation.Arguments, "pipeline_id", 0, 0, int.MaxValue);
            jobId = VendorArgs.OptionalInt(invocation.Arguments, "job_id", 0, 0, int.MaxValue);
            limit = VendorArgs.OptionalInt(invocation.Arguments, "limit", 10, 1, 50);
            maxLogChars = VendorArgs.OptionalInt(invocation.Arguments, "max_log_chars", 20_000, 1000, 100_000);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var basePath = GitLabSupport.ProjectPath(slug!);
        if (action == "lint")
        {
            var content = VendorArgs.OptionalString(invocation.Arguments, "content");
            if (string.IsNullOrWhiteSpace(content))
            {
                var file = Path.Combine(root, ".gitlab-ci.yml");
                if (!File.Exists(file))
                {
                    return CapabilityResult.Fail("No .gitlab-ci.yml was found in the project root; pass 'content' with CI YAML to validate.", "file_not_found");
                }

                content = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
            }

            var outcome = await GitLabSupport.ApiAsync(_cli, root, "POST", $"{basePath}/ci/lint", new JsonObject { ["content"] = content }, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, hint = "CI lint requires Developer role or higher and a valid .gitlab-ci.yml." });
            }

            var errors = (outcome.Data?["errors"] as JsonArray ?? []).Select(item => item?.GetValue<string>() ?? string.Empty).Where(item => item.Length > 0).ToList();
            var warnings = (outcome.Data?["warnings"] as JsonArray ?? []).Select(item => item?.GetValue<string>() ?? string.Empty).Where(item => item.Length > 0).ToList();
            var valid = outcome.Data?["valid"]?.GetValue<bool>() ?? errors.Count == 0;
            return VendorJson.Ok(new
            {
                action,
                project = slug,
                valid,
                errors,
                warnings,
                jobs = (outcome.Data?["jobs"] as JsonArray ?? []).Select(item => item?.GetValue<string>() ?? string.Empty).Where(item => item.Length > 0).ToList(),
                verification = new { linted = true, valid }
            });
        }

        if (action == "list")
        {
            var query = $"per_page={limit}";
            var statusFilter = VendorArgs.OptionalString(invocation.Arguments, "status")?.Trim();
            if (!string.IsNullOrWhiteSpace(statusFilter))
            {
                query += "&status=" + Uri.EscapeDataString(statusFilter);
            }

            var outcome = await GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/pipelines?{query}", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug });
            }

            var pipelines = (outcome.Data as JsonArray ?? []).OfType<JsonObject>().Select(ProjectPipeline).ToList();
            return VendorJson.Ok(new { action, project = slug, count = pipelines.Count, pipelines });
        }

        if (action == "status")
        {
            var endpoint = pipelineId > 0 ? $"{basePath}/pipelines/{pipelineId}" : $"{basePath}/pipelines?per_page=1";
            var outcome = await GitLabSupport.ApiAsync(_cli, root, "GET", endpoint, null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, pipelineId });
            }

            var pipeline = pipelineId > 0 ? outcome.Data as JsonObject : (outcome.Data as JsonArray)?.OfType<JsonObject>().FirstOrDefault();
            if (pipeline is null)
            {
                return VendorJson.Ok(new { action, project = slug, found = false, pipeline = (object?)null, verification = new { found = false } });
            }

            return VendorJson.Ok(new
            {
                action,
                project = slug,
                pipeline = ProjectPipeline(pipeline),
                verification = new { found = true, pipelineId = pipeline["id"]?.GetValue<long>(), status = GitLabSupport.GetString(pipeline, "status") }
            });
        }

        if (action == "jobs")
        {
            if (pipelineId == 0)
            {
                return CapabilityResult.Fail("Argument 'pipeline_id' is required for action 'jobs'.", "invalid_arguments");
            }

            var outcome = await GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/pipelines/{pipelineId}/jobs?per_page=100", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, pipelineId });
            }

            var jobs = (outcome.Data as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
            {
                id = item["id"]?.GetValue<long>(),
                name = GitLabSupport.GetString(item, "name"),
                stage = GitLabSupport.GetString(item, "stage"),
                status = GitLabSupport.GetString(item, "status"),
                allowFailure = item["allow_failure"]?.GetValue<bool>() ?? false,
                failureReason = GitLabSupport.NullableString(item, "failure_reason"),
                webUrl = GitLabSupport.NullableString(item, "web_url"),
                duration = item["duration"]?.GetValue<double>()
            }).ToList();
            return VendorJson.Ok(new
            {
                action,
                project = slug,
                pipelineId,
                count = jobs.Count,
                jobs,
                failedJobs = jobs.Where(job => job.GetType().GetProperty("status")?.GetValue(job) as string == "failed").ToList(),
                nextSteps = new[] { "Call action=log with the failed job_id to inspect its trace, then repair the pipeline configuration or source." }
            });
        }

        if (jobId == 0)
        {
            return CapabilityResult.Fail("Argument 'job_id' is required for action 'log'.", "invalid_arguments");
        }

        var jobOutcome = await GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/jobs/{jobId}", null, cancellationToken).ConfigureAwait(false);
        var traceOutcome = await _cli.RunAsync(root, ["api", $"{basePath}/jobs/{jobId}/trace", "--method", "GET"], null, cancellationToken).ConfigureAwait(false);
        if (!traceOutcome.Started)
        {
            return CapabilityResult.Fail("GitLab CLI (glab) is not available: " + traceOutcome.StartError, "glab_unavailable");
        }

        if (!traceOutcome.Succeeded)
        {
            return VendorJson.Failed(
                "Could not read job trace: " + VendorJson.Truncate((traceOutcome.StandardError + "\n" + traceOutcome.StandardOutput).Trim()),
                "gitlab_job_log_failed",
                new { project = slug, jobId });
        }

        var logText = traceOutcome.StandardOutput;
        var truncated = logText.Length > maxLogChars;
        var returned = truncated ? logText[^maxLogChars..] : logText;
        return VendorJson.Ok(new
        {
            action,
            project = slug,
            jobId,
            job = jobOutcome.Success
                ? new
                {
                    id = jobOutcome.Data?["id"]?.GetValue<long>(),
                    name = GitLabSupport.GetString(jobOutcome.Data, "name"),
                    stage = GitLabSupport.GetString(jobOutcome.Data, "stage"),
                    status = GitLabSupport.GetString(jobOutcome.Data, "status"),
                    failureReason = GitLabSupport.NullableString(jobOutcome.Data, "failure_reason"),
                    webUrl = GitLabSupport.NullableString(jobOutcome.Data, "web_url")
                }
                : null,
            truncated,
            maxLogChars,
            log = returned,
            verification = new { retrieved = logText.Length > 0, truncated }
        });
    }

    private static object ProjectPipeline(JsonObject item) => new
    {
        id = item["id"]?.GetValue<long>(),
        iid = item["iid"]?.GetValue<int>(),
        projectId = item["project_id"]?.GetValue<int>(),
        sha = GitLabSupport.NullableString(item, "sha"),
        @ref = GitLabSupport.NullableString(item, "ref"),
        status = GitLabSupport.GetString(item, "status"),
        source = GitLabSupport.NullableString(item, "source"),
        webUrl = GitLabSupport.NullableString(item, "web_url"),
        createdAt = GitLabSupport.NullableString(item, "created_at"),
        updatedAt = GitLabSupport.NullableString(item, "updated_at")
    };
}

/// <summary>
/// Manages GitLab pipelines: run a pipeline for a ref with optional variables, retry a pipeline or job, or cancel a pipeline or job.
/// Returns the accepted pipeline/job state for verification.
/// </summary>
public sealed class GitLabPipelineManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.pipeline.manage";

    private static readonly string[] Actions = ["run", "retry", "cancel"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabPipelineManageCapability() : this(new GlabCli())
    {
    }

    internal GitLabPipelineManageCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitLab pipeline management capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage GitLab Pipelines and Jobs",
        Description =
            "Runs a new GitLab pipeline for a ref with optional string variables, retries a pipeline (failed/canceled jobs) or job, " +
            "or cancels a pipeline or job. Verifies by reading the resulting pipeline/job status.",
        Tags = ["vcs", "gitlab", "ci-cd", "pipeline", "run", "retry", "cancel", "write", "network"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["gitlab-ci"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-ci-cd", "vcs-gitlab-procedure-debug-pipeline"],
        Requires = ["vcs.repository.inspect", "vcs.status.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["run", "retry", "cancel"] },
                "project": { "type": "string", "description": "Optional group/project; resolved from Git remotes when omitted." },
                "ref": { "type": "string", "description": "For run: branch or tag ref. Defaults to current branch." },
                "pipeline_id": { "type": "integer", "minimum": 1, "description": "Pipeline id for retry/cancel." },
                "job_id": { "type": "integer", "minimum": 1, "description": "Job id for retry/cancel (alternative to pipeline_id)." },
                "variables": { "type": "object", "description": "For run: pipeline variable key/value strings.", "additionalProperties": { "type": "string" } }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested pipeline management action.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int pipelineId;
        int jobId;
        try
        {
            var rawAction = VendorArgs.RequiredString(invocation.Arguments, "action");
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            pipelineId = VendorArgs.OptionalInt(invocation.Arguments, "pipeline_id", 0, 0, int.MaxValue);
            jobId = VendorArgs.OptionalInt(invocation.Arguments, "job_id", 0, 0, int.MaxValue);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var basePath = GitLabSupport.ProjectPath(slug!);
        if (action == "run")
        {
            var refName = VendorArgs.OptionalString(invocation.Arguments, "ref")?.Trim();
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
                    return CapabilityResult.Fail("Could not determine the current branch for pipeline run; pass 'ref' explicitly.", "invalid_arguments");
                }
            }

            var body = new JsonObject { ["ref"] = refName };
            if (invocation.Arguments.ValueKind == JsonValueKind.Object &&
                invocation.Arguments.TryGetProperty("variables", out var variablesElement) &&
                variablesElement.ValueKind == JsonValueKind.Object)
            {
                var variables = new JsonArray();
                foreach (var property in variablesElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        return CapabilityResult.Fail($"Pipeline variable '{property.Name}' must be a string.", "invalid_arguments");
                    }

                    variables.Add(new JsonObject { ["key"] = property.Name, ["value"] = property.Value.GetString() });
                }

                if (variables.Count > 0)
                {
                    body["variables"] = variables;
                }
            }

            var outcome = await GitLabSupport.ApiAsync(_cli, root, "POST", $"{basePath}/pipeline", body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, @ref = refName });
            }

            return VendorJson.Ok(new
            {
                action,
                project = slug,
                @ref = refName,
                pipeline = new
                {
                    id = outcome.Data?["id"]?.GetValue<long>(),
                    status = GitLabSupport.GetString(outcome.Data, "status"),
                    webUrl = GitLabSupport.NullableString(outcome.Data, "web_url"),
                    sha = GitLabSupport.NullableString(outcome.Data, "sha")
                },
                verification = new { accepted = outcome.Data?["id"] is not null, pipelineId = outcome.Data?["id"]?.GetValue<long>(), status = GitLabSupport.GetString(outcome.Data, "status") }
            });
        }

        if (pipelineId == 0 && jobId == 0)
        {
            return CapabilityResult.Fail("Provide 'pipeline_id' or 'job_id' for action '" + action + "'.", "invalid_arguments");
        }

        string endpoint;
        if (jobId > 0)
        {
            endpoint = $"{basePath}/jobs/{jobId}/{(action == "retry" ? "retry" : "cancel")}";
        }
        else
        {
            endpoint = action == "retry" ? $"{basePath}/pipelines/{pipelineId}/retry" : $"{basePath}/pipelines/{pipelineId}/cancel";
        }

        var result = await GitLabSupport.ApiAsync(_cli, root, "POST", endpoint, null, cancellationToken).ConfigureAwait(false);
        if (!result.Success)
        {
            return GitLabSupport.Failure(result, new { project = slug, action, pipelineId, jobId });
        }

        var target = jobId > 0 ? "job" : "pipeline";
        var newPipelineId = jobId == 0 && action == "retry" ? result.Data?["id"]?.GetValue<long>() : null;
        return VendorJson.Ok(new
        {
            action,
            project = slug,
            target,
            pipelineId = jobId == 0 ? (int?)pipelineId : null,
            jobId = jobId > 0 ? (int?)jobId : null,
            newPipelineId,
            result = new
            {
                id = result.Data?["id"]?.GetValue<long>(),
                status = GitLabSupport.GetString(result.Data, "status"),
                webUrl = GitLabSupport.NullableString(result.Data, "web_url")
            },
            verification = new
            {
                accepted = true,
                status = GitLabSupport.GetString(result.Data, "status"),
                verified = result.Success
            }
        });
    }
}
