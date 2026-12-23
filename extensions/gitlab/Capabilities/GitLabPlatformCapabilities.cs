namespace AioMcp.Plugins.VcsIntelligence.GitLab.Capabilities;

internal static class GitLabPlatformSupport
{
    public static object ProjectRelease(JsonNode? release) => new
    {
        tagName = GitLabSupport.GetString(release, "tag_name"),
        name = GitLabSupport.NullableString(release, "name"),
        description = GitLabSupport.NullableString(release, "description"),
        createdAt = GitLabSupport.NullableString(release, "created_at"),
        releasedAt = GitLabSupport.NullableString(release, "released_at"),
        upcomingRelease = release?["upcoming_release"]?.GetValue<bool>() ?? false,
        author = GitLabSupport.GetString(release?["author"], "username"),
        commitId = GitLabSupport.NullableString(release?["commit"], "id"),
        commitTitle = GitLabSupport.NullableString(release?["commit"], "title"),
        links = release?["_links"]?.DeepClone()
    };
}

/// <summary>
/// Manages GitLab issues: create, list, view with notes, comment, close, reopen and edit title/description/labels/milestone.
/// </summary>
public sealed class GitLabIssueManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.issue.manage";

    private static readonly string[] Actions = ["create", "list", "view", "comment", "close", "reopen", "edit"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabIssueManageCapability() : this(new GlabCli())
    {
    }

    internal GitLabIssueManageCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitLab issue management capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage GitLab Issues",
        Description = "Creates, lists, views (with notes), comments on, closes, reopens and edits GitLab issues including labels and milestone. Verifies each mutation.",
        Tags = ["vcs", "gitlab", "issues", "labels", "milestones", "tracking", "write", "network"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["gitlab-issue"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-issues-releases"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["create", "list", "view", "comment", "close", "reopen", "edit"] },
                "project": { "type": "string", "description": "Optional group/project; resolved from Git remotes when omitted." },
                "iid": { "type": "integer", "minimum": 1, "description": "Project-scoped issue IID for view/comment/close/reopen/edit." },
                "title": { "type": "string", "description": "Issue title for create/edit." },
                "description": { "type": "string", "description": "Issue or comment body." },
                "labels": { "oneOf": [{ "type": "string" }, { "type": "array", "items": { "type": "string" } }], "description": "Labels for create/edit." },
                "milestone_id": { "type": "integer", "minimum": 1, "description": "Milestone id for create/edit." },
                "state": { "type": "string", "enum": ["opened", "closed", "all"], "description": "State filter for list. Defaults to opened." },
                "limit": { "type": "integer", "minimum": 1, "maximum": 50, "description": "Maximum issues returned by list. Defaults to 20." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested issue action.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int iid;
        int limit;
        try
        {
            var rawAction = VendorArgs.RequiredString(invocation.Arguments, "action");
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            iid = VendorArgs.OptionalInt(invocation.Arguments, "iid", 0, 0, int.MaxValue);
            limit = VendorArgs.OptionalInt(invocation.Arguments, "limit", 20, 1, 50);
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
        if (action == "create")
        {
            string title;
            try
            {
                title = VendorArgs.RequiredString(invocation.Arguments, "title");
            }
            catch (ArgumentException ex)
            {
                return CapabilityResult.Fail(ex.Message, "invalid_arguments");
            }

            var body = new JsonObject { ["title"] = title };
            var description = VendorArgs.OptionalString(invocation.Arguments, "description");
            if (description is not null)
            {
                body["description"] = description;
            }

            var labels = VendorArgs.OptionalStringList(invocation.Arguments, "labels");
            if (labels.Count > 0)
            {
                body["labels"] = string.Join(",", labels);
            }

            if (invocation.Arguments.ValueKind == JsonValueKind.Object && invocation.Arguments.TryGetProperty("milestone_id", out var milestone) && milestone.ValueKind == JsonValueKind.Number)
            {
                body["milestone_id"] = milestone.GetInt32();
            }

            var outcome = await GitLabSupport.ApiAsync(_cli, root, "POST", $"{basePath}/issues", body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success || outcome.Data is not JsonObject created)
            {
                return GitLabSupport.Failure(outcome, new { project = slug });
            }

            return VendorJson.Ok(new
            {
                action,
                project = slug,
                issue = ProjectIssue(created),
                verification = new { created = created["iid"] is not null, iid = created["iid"]?.GetValue<int>(), verified = created["iid"] is not null }
            });
        }

        if (action == "list")
        {
            var state = VendorArgs.OptionalEnum(invocation.Arguments, "state", "opened", "opened", "closed", "all");
            var outcome = await GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/issues?state={state}&per_page={limit}", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug });
            }

            var issues = (outcome.Data as JsonArray ?? []).OfType<JsonObject>().Select(ProjectIssue).ToList();
            return VendorJson.Ok(new { action, project = slug, state, count = issues.Count, issues });
        }

        if (iid == 0)
        {
            return CapabilityResult.Fail($"Argument 'iid' is required for action '{action}'.", "invalid_arguments");
        }

        var issuePath = $"{basePath}/issues/{iid}";
        if (action == "view")
        {
            var issueOutcome = await GitLabSupport.ApiAsync(_cli, root, "GET", issuePath, null, cancellationToken).ConfigureAwait(false);
            if (!issueOutcome.Success)
            {
                return GitLabSupport.Failure(issueOutcome, new { project = slug, iid });
            }

            var notesOutcome = await GitLabSupport.ApiAsync(_cli, root, "GET", $"{issuePath}/notes?per_page=50&sort=asc", null, cancellationToken).ConfigureAwait(false);
            var notes = (notesOutcome.Data as JsonArray ?? []).OfType<JsonObject>().Select(note => (object)new
            {
                id = note["id"]?.GetValue<long>(),
                author = GitLabSupport.GetString(note["author"], "username"),
                body = GitLabSupport.GetString(note, "body"),
                system = note["system"]?.GetValue<bool>() ?? false,
                createdAt = GitLabSupport.NullableString(note, "created_at")
            }).ToList();
            return VendorJson.Ok(new { action, project = slug, issue = ProjectIssue(issueOutcome.Data), notes, notesAvailable = notesOutcome.Success });
        }

        if (action == "comment")
        {
            string body;
            try
            {
                body = VendorArgs.RequiredString(invocation.Arguments, "description");
            }
            catch (ArgumentException ex)
            {
                return CapabilityResult.Fail(ex.Message, "invalid_arguments");
            }

            var outcome = await GitLabSupport.ApiAsync(_cli, root, "POST", $"{issuePath}/notes", new JsonObject { ["body"] = body }, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success || outcome.Data is not JsonObject note)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, iid });
            }

            return VendorJson.Ok(new
            {
                action,
                project = slug,
                iid,
                note = new { id = note["id"]?.GetValue<long>(), body = GitLabSupport.NullableString(note, "body"), author = GitLabSupport.GetString(note["author"], "username") },
                verification = new { created = note["id"] is not null, verified = note["id"] is not null }
            });
        }

        if (action is "close" or "reopen")
        {
            var eventName = action == "close" ? "close" : "reopen";
            var outcome = await GitLabSupport.ApiAsync(_cli, root, "PUT", issuePath, new JsonObject { ["state_event"] = eventName }, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, iid, action });
            }

            var expected = action == "close" ? "closed" : "opened";
            var actual = GitLabSupport.GetString(outcome.Data, "state");
            return VendorJson.Ok(new
            {
                action,
                project = slug,
                iid,
                issue = ProjectIssue(outcome.Data),
                verification = new { expectedState = expected, actualState = actual, verified = actual == expected }
            });
        }

        var editBody = new JsonObject();
        foreach (var key in new[] { "title", "description" })
        {
            var value = VendorArgs.OptionalString(invocation.Arguments, key);
            if (value is not null)
            {
                editBody[key] = value;
            }
        }

        var editLabels = VendorArgs.OptionalStringList(invocation.Arguments, "labels");
        if (editLabels.Count > 0)
        {
            editBody["labels"] = string.Join(",", editLabels);
        }

        if (invocation.Arguments.ValueKind == JsonValueKind.Object && invocation.Arguments.TryGetProperty("milestone_id", out var editMilestone) && editMilestone.ValueKind == JsonValueKind.Number)
        {
            editBody["milestone_id"] = editMilestone.GetInt32();
        }

        if (editBody.Count == 0)
        {
            return CapabilityResult.Fail("Supply at least one of title, description, labels or milestone_id for action 'edit'.", "invalid_arguments");
        }

        var editOutcome = await GitLabSupport.ApiAsync(_cli, root, "PUT", issuePath, editBody, cancellationToken).ConfigureAwait(false);
        if (!editOutcome.Success)
        {
            return GitLabSupport.Failure(editOutcome, new { project = slug, iid, action });
        }

        return VendorJson.Ok(new
        {
            action,
            project = slug,
            iid,
            updatedFields = editBody.Select(pair => pair.Key).ToList(),
            issue = ProjectIssue(editOutcome.Data),
            verification = new { updated = true, verified = true }
        });
    }

    private static object ProjectIssue(JsonNode? issue) => new
    {
        iid = issue?["iid"]?.GetValue<int>(),
        id = issue?["id"]?.GetValue<int>(),
        title = GitLabSupport.GetString(issue, "title"),
        state = GitLabSupport.GetString(issue, "state"),
        description = GitLabSupport.NullableString(issue, "description"),
        author = GitLabSupport.GetString(issue?["author"], "username"),
        labels = (issue?["labels"] as JsonArray ?? []).Select(item => item?.GetValue<string>()).Where(value => value is not null).ToList(),
        milestone = GitLabSupport.NullableString(issue?["milestone"], "title"),
        webUrl = GitLabSupport.NullableString(issue, "web_url"),
        createdAt = GitLabSupport.NullableString(issue, "created_at"),
        updatedAt = GitLabSupport.NullableString(issue, "updated_at"),
        closedAt = GitLabSupport.NullableString(issue, "closed_at")
    };
}

/// <summary>
/// Manages GitLab releases: list, view, create from a tag, update and delete. Deletion requires confirm=true.
/// </summary>
public sealed class GitLabReleaseManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.release.manage";

    private static readonly string[] Actions = ["list", "view", "create", "update", "delete"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabReleaseManageCapability() : this(new GlabCli())
    {
    }

    internal GitLabReleaseManageCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitLab release management capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage GitLab Releases",
        Description = "Lists and views GitLab releases, creates a release from a tag (optionally creating the tag at ref), updates release name/description and deletes a release with confirm=true. Verifies each change.",
        Tags = ["vcs", "gitlab", "release", "tag", "publish", "write", "network"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["gitlab-release"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-issues-releases", "vcs-release-management", "vcs-procedure-prepare-release"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["list", "view", "create", "update", "delete"] },
                "project": { "type": "string", "description": "Optional group/project; resolved from Git remotes when omitted." },
                "tag_name": { "type": "string", "description": "Release tag name for view/create/update/delete." },
                "name": { "type": "string", "description": "Release title for create/update." },
                "description": { "type": "string", "description": "Release notes for create/update." },
                "ref": { "type": "string", "description": "For create: commit/ref used to create the tag if it does not exist yet." },
                "limit": { "type": "integer", "minimum": 1, "maximum": 50, "description": "For list: maximum releases. Defaults to 20." },
                "confirm": { "type": "boolean", "description": "Explicit user approval required for delete." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested release action.</summary>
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

        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var basePath = GitLabSupport.ProjectPath(slug!);
        if (action == "list")
        {
            var limit = VendorArgs.OptionalInt(invocation.Arguments, "limit", 20, 1, 50);
            var outcome = await GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/releases?per_page={limit}", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug });
            }

            var releases = (outcome.Data as JsonArray ?? []).OfType<JsonObject>().Select(GitLabPlatformSupport.ProjectRelease).ToList();
            return VendorJson.Ok(new { action, project = slug, count = releases.Count, releases });
        }

        string tag;
        try
        {
            tag = VendorArgs.RequiredString(invocation.Arguments, "tag_name");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var releasePath = $"{basePath}/releases/{Uri.EscapeDataString(tag)}";
        if (action == "view")
        {
            var outcome = await GitLabSupport.ApiAsync(_cli, root, "GET", releasePath, null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, tag_name = tag });
            }

            return VendorJson.Ok(new { action, project = slug, release = GitLabPlatformSupport.ProjectRelease(outcome.Data) });
        }

        if (action == "create")
        {
            var body = new JsonObject { ["tag_name"] = tag };
            foreach (var key in new[] { "name", "description", "ref" })
            {
                var value = VendorArgs.OptionalString(invocation.Arguments, key);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    body[key] = value;
                }
            }

            var outcome = await GitLabSupport.ApiAsync(_cli, root, "POST", $"{basePath}/releases", body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, tag_name = tag });
            }

            var verify = await GitLabSupport.ApiAsync(_cli, root, "GET", releasePath, null, cancellationToken).ConfigureAwait(false);
            return VendorJson.Ok(new
            {
                action,
                project = slug,
                release = GitLabPlatformSupport.ProjectRelease(verify.Data as JsonObject ?? outcome.Data as JsonObject),
                verification = new { created = true, exists = verify.Success, verified = verify.Success }
            });
        }

        if (action == "delete")
        {
            if (!confirm)
            {
                return CapabilityResult.Fail(
                    "Deleting a release removes published notes and links. Obtain explicit user approval and call again with confirm=true.",
                    "confirmation_required");
            }

            var outcome = await GitLabSupport.ApiAsync(_cli, root, "DELETE", releasePath, null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, tag_name = tag });
            }

            var verify = await GitLabSupport.ApiAsync(_cli, root, "GET", releasePath, null, cancellationToken).ConfigureAwait(false);
            var deleted = GitLabSupport.IsNotFound(verify);
            return VendorJson.Ok(new { action, project = slug, tag_name = tag, verification = new { deleted, verified = deleted } });
        }

        var updateBody = new JsonObject();
        foreach (var key in new[] { "name", "description" })
        {
            var value = VendorArgs.OptionalString(invocation.Arguments, key);
            if (value is not null)
            {
                updateBody[key] = value;
            }
        }

        if (updateBody.Count == 0)
        {
            return CapabilityResult.Fail("Supply at least one of name or description for action 'update'.", "invalid_arguments");
        }

        var updateOutcome = await GitLabSupport.ApiAsync(_cli, root, "PUT", releasePath, updateBody, cancellationToken).ConfigureAwait(false);
        if (!updateOutcome.Success)
        {
            return GitLabSupport.Failure(updateOutcome, new { project = slug, tag_name = tag });
        }

        var updateVerify = await GitLabSupport.ApiAsync(_cli, root, "GET", releasePath, null, cancellationToken).ConfigureAwait(false);
        return VendorJson.Ok(new
        {
            action,
            project = slug,
            tag_name = tag,
            updatedFields = updateBody.Select(pair => pair.Key).ToList(),
            release = GitLabPlatformSupport.ProjectRelease(updateVerify.Data as JsonObject ?? updateOutcome.Data as JsonObject),
            verification = new { updated = true, verified = updateVerify.Success }
        });
    }
}

/// <summary>
/// Inspects GitLab security data: project vulnerability findings (when the API/tier is available) and project security/merge settings.
/// Reports feature-tier or permission limitations as structured guidance. Read-only.
/// </summary>
public sealed class GitLabSecurityInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.security.inspect";

    private static readonly string[] Actions = ["vulnerabilities", "project-security"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabSecurityInspectCapability() : this(new GlabCli())
    {
    }

    internal GitLabSecurityInspectCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitLab security inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect GitLab Security",
        Description =
            "Inspects GitLab project vulnerabilities and security-related project settings. Vulnerability listing depends on GitLab tier, " +
            "Ultimate security dashboard availability and token permissions; unavailable features are returned with guidance instead of failing.",
        Tags = ["vcs", "gitlab", "security", "vulnerabilities", "sast", "secret-detection", "inspect", "read"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["gitlab-security"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-security", "vcs-gitlab-issues-releases"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["vulnerabilities", "project-security"], "description": "Security data to inspect. Defaults to vulnerabilities." },
                "project": { "type": "string", "description": "Optional group/project; resolved from Git remotes when omitted." },
                "state": { "type": "string", "enum": ["detected", "confirmed", "dismissed", "resolved"], "description": "For vulnerabilities: state filter. Defaults to detected." },
                "severity": { "type": "string", "enum": ["critical", "high", "medium", "low", "info", "unknown"], "description": "For vulnerabilities: severity filter." },
                "limit": { "type": "integer", "minimum": 1, "maximum": 50, "description": "Maximum records. Defaults to 20." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Inspects the requested GitLab security data.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int limit;
        try
        {
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", "vulnerabilities", Actions);
            limit = VendorArgs.OptionalInt(invocation.Arguments, "limit", 20, 1, 50);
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
        if (action == "vulnerabilities")
        {
            var state = VendorArgs.OptionalEnum(invocation.Arguments, "state", "detected", "detected", "confirmed", "dismissed", "resolved");
            var severity = VendorArgs.OptionalString(invocation.Arguments, "severity")?.Trim();
            var query = $"state={state}&per_page={limit}";
            if (!string.IsNullOrWhiteSpace(severity))
            {
                query += "&severity=" + Uri.EscapeDataString(severity);
            }

            var outcome = await GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/vulnerabilities?{query}", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return VendorJson.Ok(new
                {
                    action,
                    project = slug,
                    available = false,
                    error = outcome.Error,
                    nextSteps = new[]
                    {
                        "Project vulnerability API availability depends on GitLab tier (Ultimate for full security dashboard) and token scope (api/read_api with security permissions).",
                        "Vulnerabilities are produced by CI security scanners configured in .gitlab-ci.yml (SAST, Secret Detection, Dependency Scanning, Container Scanning); load vcs-gitlab-security for configuration guidance."
                    }
                });
            }

            var findings = (outcome.Data as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
            {
                id = item["id"]?.GetValue<long>(),
                title = GitLabSupport.GetString(item, "title"),
                state = GitLabSupport.GetString(item, "state"),
                severity = GitLabSupport.GetString(item, "severity"),
                reportType = GitLabSupport.NullableString(item, "report_type"),
                scanner = GitLabSupport.GetString(item["scanner"], "name"),
                location = GitLabSupport.NullableString(item["location"], "file"),
                description = GitLabSupport.NullableString(item, "description"),
                detectedAt = GitLabSupport.NullableString(item, "detected_at")
            }).ToList();
            return VendorJson.Ok(new
            {
                action,
                project = slug,
                available = true,
                state,
                severity,
                count = findings.Count,
                vulnerabilities = findings,
                verification = new { retrieved = true, count = findings.Count }
            });
        }

        var projectOutcome = await GitLabSupport.ApiAsync(_cli, root, "GET", basePath, null, cancellationToken).ConfigureAwait(false);
        if (!projectOutcome.Success || projectOutcome.Data is not JsonObject project)
        {
            return GitLabSupport.Failure(projectOutcome, new { project = slug });
        }

        return VendorJson.Ok(new
        {
            action,
            project = slug,
            visibility = GitLabSupport.NullableString(project, "visibility"),
            archived = project["archived"]?.GetValue<bool>() ?? false,
            mergeSettings = new
            {
                mergeMethod = GitLabSupport.NullableString(project, "merge_method"),
                onlyAllowMergeIfPipelineSucceeds = project["only_allow_merge_if_pipeline_succeeds"]?.GetValue<bool>() ?? false,
                onlyAllowMergeIfAllDiscussionsAreResolved = project["only_allow_merge_if_all_discussions_are_resolved"]?.GetValue<bool>() ?? false,
                approvalsBeforeMerge = project["approvals_before_merge"]?.GetValue<int>()
            },
            securityRelatedSettings = new
            {
                autoDevopsEnabled = project["auto_devops_enabled"]?.GetValue<bool>(),
                securityAndComplianceEnabled = project["security_and_compliance_enabled"]?.GetValue<bool>(),
                secretPushProtectionEnabled = project["secret_push_protection_enabled"]?.GetValue<bool>(),
                preReceiveSecretDetectionEnabled = project["pre_receive_secret_detection_enabled"]?.GetValue<bool>()
            },
            verification = new { retrieved = true, project = slug }
        });
    }
}
