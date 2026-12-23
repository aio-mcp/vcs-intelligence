namespace AioMcp.Plugins.VcsIntelligence.GitLab.Capabilities;

/// <summary>
/// Verifies GitLab CLI (glab) availability and authentication state, returning structured status and remediation steps.
/// </summary>
public sealed class GitLabAuthStatusCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.auth.status";

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabAuthStatusCapability() : this(new GlabCli())
    {
    }

    internal GitLabAuthStatusCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitLab authentication status capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Check GitLab CLI Authentication",
        Description = "Checks whether the GitLab CLI (glab) is installed and authenticated, returning version, host/account status and remediation steps. Read-only and never prints tokens.",
        Tags = ["vcs", "gitlab", "auth", "status", "verify", "read"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["auth-status"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-projects", "vcs-gitlab-procedure-publish-change"],
        InputSchema = JsonNode.Parse("""{"type":"object","properties":{},"additionalProperties":false}""")
    };

    /// <summary>Checks GitLab CLI availability and authentication.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var root = invocation.Services.Project.RootPath;
        var versionTask = _cli.RunAsync(root, ["--version"], null, cancellationToken);
        var statusTask = _cli.RunAsync(root, ["auth", "status"], null, cancellationToken);
        await Task.WhenAll(versionTask, statusTask).ConfigureAwait(false);
        var version = versionTask.Result;
        var status = statusTask.Result;
        var available = status.Started;
        var authenticated = status.Succeeded;
        var lines = (status.StandardOutput + "\n" + status.StandardError)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(20)
            .ToList();
        var steps = new List<string>();
        if (!available)
        {
            steps.Add("Install the GitLab CLI (glab) from https://gitlab.com/gitlab-org/cli and ensure it is on PATH (or set VCS_GLAB_EXECUTABLE).");
            steps.Add("Authenticate with glab auth login or provide GITLAB_TOKEN/GL_TOKEN for the plugin process.");
        }
        else if (!authenticated)
        {
            steps.Add("Run glab auth login or set GITLAB_TOKEN/GL_TOKEN with api scope.");
        }
        else
        {
            steps.Add("GitLab CLI is ready for vcs.gitlab.* capabilities. Respect protected branches and explicit approval for destructive actions.");
        }

        return VendorJson.Ok(new
        {
            available,
            authenticated,
            version = version.Succeeded ? version.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() : null,
            host = System.Environment.GetEnvironmentVariable("VCS_GITLAB_HOST") ?? "gitlab.com",
            status = lines,
            nextSteps = steps,
            verification = new { available, authenticated }
        });
    }
}

/// <summary>
/// Inspects a GitLab project: metadata, merge/CI settings, protected branches, members and mirroring configuration. Read-only.
/// </summary>
public sealed class GitLabProjectInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.project.inspect";

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabProjectInspectCapability() : this(new GlabCli())
    {
    }

    internal GitLabProjectInspectCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitLab project inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect GitLab Project",
        Description = "Returns GitLab project metadata and settings, protected branches, members and mirroring configuration. Resolves the project from Git remotes via vcs.repository.inspect when project is omitted.",
        Tags = ["vcs", "gitlab", "project", "inspect", "read", "members", "protected-branches", "mirroring"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["gitlab-project"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-projects", "vcs-gitlab-procedure-protect-project"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {
                "project": { "type": "string", "description": "Optional group/project (with subgroups) or GitLab URL. Defaults to the project detected from Git remotes." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Inspects the GitLab project.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var basePath = GitLabSupport.ProjectPath(slug!);
        var projectTask = GitLabSupport.ApiAsync(_cli, root, "GET", basePath, null, cancellationToken);
        var protectedTask = GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/protected_branches?per_page=100", null, cancellationToken);
        var membersTask = GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/members/all?per_page=100", null, cancellationToken);
        await Task.WhenAll(projectTask, protectedTask, membersTask).ConfigureAwait(false);

        if (!projectTask.Result.Success || projectTask.Result.Data is not JsonObject project)
        {
            return GitLabSupport.Failure(projectTask.Result, new { project = slug });
        }

        var protectedBranches = (protectedTask.Result.Data as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
        {
            name = GitLabSupport.GetString(item, "name"),
            allowForcePush = item["allow_force_push"]?.GetValue<bool>() ?? false,
            codeOwnerApprovalRequired = item["code_owner_approval_required"]?.GetValue<bool>() ?? false,
            pushAccessLevels = (item["push_access_levels"] as JsonArray ?? []).OfType<JsonObject>().Select(level => (object)new
            {
                accessLevel = level["access_level"]?.GetValue<int>(),
                accessLevelDescription = GitLabSupport.NullableString(level, "access_level_description")
            }).ToList(),
            mergeAccessLevels = (item["merge_access_levels"] as JsonArray ?? []).OfType<JsonObject>().Select(level => (object)new
            {
                accessLevel = level["access_level"]?.GetValue<int>(),
                accessLevelDescription = GitLabSupport.NullableString(level, "access_level_description")
            }).ToList()
        }).ToList();

        object members = membersTask.Result.Success
            ? new
            {
                available = true,
                items = (membersTask.Result.Data as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
                {
                    id = item["id"]?.GetValue<int>(),
                    username = GitLabSupport.GetString(item, "username"),
                    name = GitLabSupport.GetString(item, "name"),
                    accessLevel = item["access_level"]?.GetValue<int>(),
                    state = GitLabSupport.NullableString(item, "state")
                }).ToList()
            }
            : new { available = false, reason = membersTask.Result.Error };

        return VendorJson.Ok(new
        {
            project = new
            {
                slug,
                id = project["id"]?.GetValue<int>(),
                name = GitLabSupport.GetString(project, "name"),
                pathWithNamespace = GitLabSupport.GetString(project, "path_with_namespace"),
                description = GitLabSupport.NullableString(project, "description"),
                visibility = GitLabSupport.NullableString(project, "visibility"),
                defaultBranch = GitLabSupport.GetString(project, "default_branch"),
                webUrl = GitLabSupport.NullableString(project, "web_url"),
                httpUrlToRepo = GitLabSupport.NullableString(project, "http_url_to_repo"),
                archived = project["archived"]?.GetValue<bool>() ?? false,
                mergedAt = GitLabSupport.NullableString(project, "last_activity_at"),
                mergeMethod = GitLabSupport.NullableString(project, "merge_method"),
                removeSourceBranchAfterMerge = project["remove_source_branch_after_merge"]?.GetValue<bool>() ?? false,
                onlyAllowMergeIfPipelineSucceeds = project["only_allow_merge_if_pipeline_succeeds"]?.GetValue<bool>() ?? false,
                onlyAllowMergeIfAllDiscussionsAreResolved = project["only_allow_merge_if_all_discussions_are_resolved"]?.GetValue<bool>() ?? false,
                squashOption = GitLabSupport.NullableString(project, "squash_option"),
                approvalsBeforeMerge = project["approvals_before_merge"]?.GetValue<int>(),
                autoDevopsEnabled = project["auto_devops_enabled"]?.GetValue<bool>(),
                mirror = project["mirror"]?.GetValue<bool>() ?? false,
                mirrorTriggerBuilds = project["mirror_trigger_builds"]?.GetValue<bool>() ?? false,
                onlyMirrorProtectedBranches = project["only_mirror_protected_branches"]?.GetValue<bool>() ?? false,
                mirrorOverwritesDivergedBranches = project["mirror_overwrites_diverged_branches"]?.GetValue<bool>() ?? false
            },
            protectedBranches,
            protectedBranchesAvailable = protectedTask.Result.Success,
            members,
            verification = new { projectFound = true, projectId = project["id"]?.GetValue<int>() }
        });
    }
}

/// <summary>
/// Administers a GitLab project: create, edit settings, configure local Git remote via vcs.remote.manage,
/// protect/unprotect branches, add/remove members and configure pull or push mirroring.
/// Destructive/administrative removals require confirm=true.
/// </summary>
public sealed class GitLabProjectManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.project.manage";

    private static readonly string[] Actions = ["create", "edit", "configure-remote", "protect-branch", "unprotect-branch", "add-member", "remove-member", "configure-mirror"];

    private static readonly IReadOnlyDictionary<string, int> AccessLevels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["guest"] = 10, ["reporter"] = 20, ["developer"] = 30, ["maintainer"] = 40, ["owner"] = 50
    };

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabProjectManageCapability() : this(new GlabCli())
    {
    }

    internal GitLabProjectManageCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitLab project administration capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage GitLab Project",
        Description =
            "Creates or edits GitLab projects, configures the local Git remote (reusing vcs.remote.manage), protects or unprotects branches, " +
            "adds or removes members with role-based access levels, and configures pull or push repository mirroring. Removal actions require confirm=true.",
        Tags = ["vcs", "gitlab", "project", "protected-branches", "members", "mirroring", "admin", "write", "network"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["gitlab-project-admin"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-projects", "vcs-branch-protection", "vcs-gitlab-procedure-protect-project"],
        Requires = ["vcs.repository.inspect", "vcs.remote.manage"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["create", "edit", "configure-remote", "protect-branch", "unprotect-branch", "add-member", "remove-member", "configure-mirror"] },
                "project": { "type": "string", "description": "group/project (including subgroups) or GitLab URL; resolved from remotes when omitted." },
                "name": { "type": "string", "description": "Project name for create; username for add-member/remove-member." },
                "path": { "type": "string", "description": "Project path/slug for create." },
                "description": { "type": "string", "description": "Project description for create/edit." },
                "visibility": { "type": "string", "enum": ["private", "internal", "public"], "description": "Visibility for create/edit. Defaults to private for create." },
                "initialize_with_readme": { "type": "boolean", "description": "For create: initialize repository with a README. Defaults to false." },
                "default_branch": { "type": "string", "description": "For edit: default branch name." },
                "remove_source_branch_after_merge": { "type": "boolean", "description": "For edit: delete source branch after merge." },
                "only_allow_merge_if_pipeline_succeeds": { "type": "boolean", "description": "For edit: require successful pipeline to merge." },
                "only_allow_merge_if_all_discussions_are_resolved": { "type": "boolean", "description": "For edit: require resolved discussions to merge." },
                "squash_option": { "type": "string", "enum": ["never", "always", "default_on", "default_off"], "description": "For edit: squash option." },
                "merge_method": { "type": "string", "enum": ["merge", "rebase_merge", "ff"], "description": "For edit: merge method." },
                "remote_name": { "type": "string", "description": "For configure-remote: remote name. Defaults to origin." },
                "url": { "type": "string", "description": "For configure-remote/configure-mirror: URL." },
                "branch": { "type": "string", "description": "Branch name for protect-branch/unprotect-branch." },
                "push_access_level": { "type": "string", "enum": ["guest", "reporter", "developer", "maintainer", "owner"], "description": "For protect-branch: minimum role allowed to push. Defaults to maintainer." },
                "merge_access_level": { "type": "string", "enum": ["guest", "reporter", "developer", "maintainer", "owner"], "description": "For protect-branch: minimum role allowed to merge. Defaults to maintainer." },
                "allow_force_push": { "type": "boolean", "description": "For protect-branch: allow force push. Defaults to false." },
                "code_owner_approval_required": { "type": "boolean", "description": "For protect-branch: require code owner approval. Defaults to false." },
                "access_level": { "type": "string", "enum": ["guest", "reporter", "developer", "maintainer", "owner"], "description": "For add-member: member role. Defaults to developer." },
                "direction": { "type": "string", "enum": ["pull", "push"], "description": "For configure-mirror: mirror direction. Defaults to pull." },
                "mirror_trigger_builds": { "type": "boolean", "description": "For configure-mirror pull: trigger pipelines for mirror updates. Defaults to false." },
                "only_mirror_protected_branches": { "type": "boolean", "description": "For configure-mirror: mirror only protected branches. Defaults to false." },
                "mirror_overwrites_diverged_branches": { "type": "boolean", "description": "For configure-mirror pull: overwrite diverged branches. Defaults to false." },
                "confirm": { "type": "boolean", "description": "Explicit user approval required for unprotect-branch and remove-member." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested project administration action.</summary>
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

        return action switch
        {
            "create" => await CreateAsync(invocation, cancellationToken).ConfigureAwait(false),
            "edit" => await EditAsync(invocation, cancellationToken).ConfigureAwait(false),
            "configure-remote" => await ConfigureRemoteAsync(invocation, cancellationToken).ConfigureAwait(false),
            "protect-branch" => await ProtectBranchAsync(invocation, cancellationToken).ConfigureAwait(false),
            "unprotect-branch" => await UnprotectBranchAsync(invocation, confirm, cancellationToken).ConfigureAwait(false),
            "add-member" => await AddMemberAsync(invocation, cancellationToken).ConfigureAwait(false),
            "remove-member" => await RemoveMemberAsync(invocation, confirm, cancellationToken).ConfigureAwait(false),
            "configure-mirror" => await ConfigureMirrorAsync(invocation, cancellationToken).ConfigureAwait(false),
            _ => CapabilityResult.Fail($"Unsupported project action '{action}'.", "invalid_arguments")
        };
    }

    private async Task<CapabilityResult> CreateAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string name;
        try
        {
            name = VendorArgs.RequiredString(invocation.Arguments, "name");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var visibility = VendorArgs.OptionalEnum(invocation.Arguments, "visibility", "private", "private", "internal", "public");
        var body = new JsonObject
        {
            ["name"] = name,
            ["visibility"] = visibility,
            ["initialize_with_readme"] = VendorArgs.OptionalBool(invocation.Arguments, "initialize_with_readme", false)
        };
        var path = VendorArgs.OptionalString(invocation.Arguments, "path")?.Trim();
        if (!string.IsNullOrWhiteSpace(path))
        {
            body["path"] = path;
        }

        var description = VendorArgs.OptionalString(invocation.Arguments, "description");
        if (description is not null)
        {
            body["description"] = description;
        }

        var outcome = await GitLabSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "POST", "projects", body, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success || outcome.Data is not JsonObject created)
        {
            return GitLabSupport.Failure(outcome, new { projectName = name });
        }

        var id = created["id"]?.GetValue<int>();
        return VendorJson.Ok(new
        {
            action = "create",
            project = new
            {
                id,
                pathWithNamespace = GitLabSupport.GetString(created, "path_with_namespace"),
                webUrl = GitLabSupport.NullableString(created, "web_url"),
                httpUrlToRepo = GitLabSupport.NullableString(created, "http_url_to_repo"),
                visibility = GitLabSupport.NullableString(created, "visibility"),
                defaultBranch = GitLabSupport.NullableString(created, "default_branch")
            },
            verification = new { created = id is not null, projectId = id, verified = id is not null },
            nextSteps = new[]
            {
                "Use action=configure-remote to point the local origin remote at the new project.",
                "Protect the default branch with action=protect-branch and configure merge settings with action=edit."
            }
        });
    }

    private async Task<CapabilityResult> EditAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var body = new JsonObject();
        foreach (var key in new[] { "description", "default_branch", "remove_source_branch_after_merge", "only_allow_merge_if_pipeline_succeeds", "only_allow_merge_if_all_discussions_are_resolved" })
        {
            if (invocation.Arguments.ValueKind == JsonValueKind.Object && invocation.Arguments.TryGetProperty(key, out var raw))
            {
                if (raw.ValueKind == JsonValueKind.String)
                {
                    body[key] = raw.GetString();
                }
                else if (raw.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    body[key] = raw.GetBoolean();
                }
            }
        }

        foreach (var key in new[] { "visibility", "squash_option", "merge_method" })
        {
            var value = VendorArgs.OptionalString(invocation.Arguments, key)?.Trim();
            if (!string.IsNullOrWhiteSpace(value))
            {
                body[key] = value;
            }
        }

        if (body.Count == 0)
        {
            return CapabilityResult.Fail("No editable project settings were supplied.", "invalid_arguments");
        }

        var path = GitLabSupport.ProjectPath(slug!);
        var outcome = await GitLabSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "PUT", path, body, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success || outcome.Data is not JsonObject updated)
        {
            return GitLabSupport.Failure(outcome, new { project = slug });
        }

        return VendorJson.Ok(new
        {
            action = "edit",
            project = slug,
            updatedFields = body.Select(pair => pair.Key).ToList(),
            settings = new
            {
                description = GitLabSupport.NullableString(updated, "description"),
                visibility = GitLabSupport.NullableString(updated, "visibility"),
                defaultBranch = GitLabSupport.NullableString(updated, "default_branch"),
                mergeMethod = GitLabSupport.NullableString(updated, "merge_method"),
                squashOption = GitLabSupport.NullableString(updated, "squash_option"),
                removeSourceBranchAfterMerge = updated["remove_source_branch_after_merge"]?.GetValue<bool>() ?? false
            },
            verification = new { updated = true, updatedFields = body.Select(pair => pair.Key).ToList(), verified = true }
        });
    }

    private async Task<CapabilityResult> ConfigureRemoteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var execution = invocation.Execution;
        if (execution is null)
        {
            return CapabilityResult.Fail("Configuring the local remote requires an active execution context to compose vcs.remote.manage.", "execution_context_unavailable");
        }

        var remoteName = VendorArgs.OptionalString(invocation.Arguments, "remote_name")?.Trim();
        remoteName = string.IsNullOrWhiteSpace(remoteName) ? "origin" : remoteName;
        var url = VendorArgs.OptionalString(invocation.Arguments, "url")?.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            var projectOutcome = await GitLabSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "GET", GitLabSupport.ProjectPath(slug!), null, cancellationToken).ConfigureAwait(false);
            if (!projectOutcome.Success)
            {
                return GitLabSupport.Failure(projectOutcome, new { project = slug });
            }

            url = GitLabSupport.GetString(projectOutcome.Data, "http_url_to_repo");
            if (string.IsNullOrWhiteSpace(url))
            {
                url = $"https://{System.Environment.GetEnvironmentVariable("VCS_GITLAB_HOST") ?? "gitlab.com"}/{slug}.git";
            }
        }

        var list = await execution.InvokeAsync("vcs.remote.manage", AioJson.FromObject(new { action = "list" }), cancellationToken).ConfigureAwait(false);
        if (!list.Success)
        {
            return CapabilityResult.Fail($"Could not list Git remotes: {list.Error}", list.ErrorCode ?? "remote_list_failed");
        }

        var exists = list.Output?["remotes"] is JsonArray remotes &&
                     remotes.OfType<JsonObject>().Any(remote => string.Equals(remote["name"]?.GetValue<string>(), remoteName, StringComparison.Ordinal));
        var coreResult = await execution.InvokeAsync(
            "vcs.remote.manage",
            AioJson.FromObject(new { action = exists ? "set-url" : "add", name = remoteName, url }),
            cancellationToken).ConfigureAwait(false);
        if (!coreResult.Success)
        {
            return new CapabilityResult
            {
                Success = false,
                Error = coreResult.Error ?? "Configuring the Git remote failed.",
                ErrorCode = coreResult.ErrorCode ?? "remote_configuration_failed",
                Output = coreResult.Output?.DeepClone()
            };
        }

        return VendorJson.Ok(new
        {
            action = "configure-remote",
            project = slug,
            remoteName,
            url,
            remoteAction = exists ? "set-url" : "add",
            remote = coreResult.Output?["remote"]?.DeepClone(),
            verification = new { configured = true, remoteName, url, alreadyExisted = exists }
        });
    }

    private async Task<CapabilityResult> ProtectBranchAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        string branch;
        try
        {
            branch = VendorArgs.RequiredString(invocation.Arguments, "branch");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var pushRole = VendorArgs.OptionalEnum(invocation.Arguments, "push_access_level", "maintainer", "guest", "reporter", "developer", "maintainer", "owner");
        var mergeRole = VendorArgs.OptionalEnum(invocation.Arguments, "merge_access_level", "maintainer", "guest", "reporter", "developer", "maintainer", "owner");
        var body = new JsonObject
        {
            ["name"] = branch,
            ["push_access_level"] = AccessLevels[pushRole],
            ["merge_access_level"] = AccessLevels[mergeRole],
            ["allow_force_push"] = VendorArgs.OptionalBool(invocation.Arguments, "allow_force_push", false),
            ["code_owner_approval_required"] = VendorArgs.OptionalBool(invocation.Arguments, "code_owner_approval_required", false)
        };
        var basePath = GitLabSupport.ProjectPath(slug!);
        var outcome = await GitLabSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "POST", $"{basePath}/protected_branches", body, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            return GitLabSupport.Failure(outcome, new { project = slug, branch, hint = "Protecting branches usually requires maintainer/owner permission." });
        }

        var verify = await GitLabSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "GET", $"{basePath}/protected_branches?per_page=100", null, cancellationToken).ConfigureAwait(false);
        var present = (verify.Data as JsonArray ?? []).OfType<JsonObject>().Any(item => string.Equals(GitLabSupport.GetString(item, "name"), branch, StringComparison.Ordinal));
        return VendorJson.Ok(new
        {
            action = "protect-branch",
            project = slug,
            branch,
            pushAccessLevel = pushRole,
            mergeAccessLevel = mergeRole,
            allowForcePush = body["allow_force_push"]?.GetValue<bool>() ?? false,
            codeOwnerApprovalRequired = body["code_owner_approval_required"]?.GetValue<bool>() ?? false,
            verification = new { @protected = present, verified = present }
        });
    }

    private async Task<CapabilityResult> UnprotectBranchAsync(CapabilityInvocation invocation, bool confirm, CancellationToken cancellationToken)
    {
        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Removing branch protection exposes the branch to unreviewed pushes and force pushes. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        string branch;
        try
        {
            branch = VendorArgs.RequiredString(invocation.Arguments, "branch");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var basePath = GitLabSupport.ProjectPath(slug!);
        var outcome = await GitLabSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "DELETE", $"{basePath}/protected_branches/{Uri.EscapeDataString(branch)}", null, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            return GitLabSupport.Failure(outcome, new { project = slug, branch });
        }

        var verify = await GitLabSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "GET", $"{basePath}/protected_branches?per_page=100", null, cancellationToken).ConfigureAwait(false);
        var stillPresent = (verify.Data as JsonArray ?? []).OfType<JsonObject>().Any(item => string.Equals(GitLabSupport.GetString(item, "name"), branch, StringComparison.Ordinal));
        var removed = verify.Success && !stillPresent;
        return VendorJson.Ok(new { action = "unprotect-branch", project = slug, branch, verification = new { removed, verified = removed } });
    }

    private async Task<CapabilityResult> AddMemberAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        string username;
        try
        {
            username = VendorArgs.RequiredString(invocation.Arguments, "name");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var role = VendorArgs.OptionalEnum(invocation.Arguments, "access_level", "developer", "guest", "reporter", "developer", "maintainer", "owner");
        var root = invocation.Services.Project.RootPath;
        var users = await GitLabSupport.ApiAsync(_cli, root, "GET", $"users?username={Uri.EscapeDataString(username)}", null, cancellationToken).ConfigureAwait(false);
        var user = (users.Data as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault();
        var userId = user?["id"]?.GetValue<int>();
        if (userId is null)
        {
            return CapabilityResult.Fail($"GitLab user '{username}' was not found or is not visible to the authenticated account.", "user_not_found");
        }

        var basePath = GitLabSupport.ProjectPath(slug!);
        var outcome = await GitLabSupport.ApiAsync(_cli, root, "POST", $"{basePath}/members", new JsonObject { ["user_id"] = userId.Value, ["access_level"] = AccessLevels[role] }, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            return GitLabSupport.Failure(outcome, new { project = slug, username, role });
        }

        var verify = await GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/members/all/{userId.Value}", null, cancellationToken).ConfigureAwait(false);
        return VendorJson.Ok(new
        {
            action = "add-member",
            project = slug,
            username,
            userId,
            role,
            accessLevel = AccessLevels[role],
            verification = new
            {
                member = verify.Success,
                actualAccessLevel = verify.Data?["access_level"]?.GetValue<int>(),
                verified = verify.Success
            }
        });
    }

    private async Task<CapabilityResult> RemoveMemberAsync(CapabilityInvocation invocation, bool confirm, CancellationToken cancellationToken)
    {
        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Removing a member revokes their access to the project. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        string username;
        try
        {
            username = VendorArgs.RequiredString(invocation.Arguments, "name");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var root = invocation.Services.Project.RootPath;
        var users = await GitLabSupport.ApiAsync(_cli, root, "GET", $"users?username={Uri.EscapeDataString(username)}", null, cancellationToken).ConfigureAwait(false);
        var userId = (users.Data as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault()?["id"]?.GetValue<int>();
        if (userId is null)
        {
            return CapabilityResult.Fail($"GitLab user '{username}' was not found or is not visible to the authenticated account.", "user_not_found");
        }

        var basePath = GitLabSupport.ProjectPath(slug!);
        var outcome = await GitLabSupport.ApiAsync(_cli, root, "DELETE", $"{basePath}/members/{userId.Value}", null, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            return GitLabSupport.Failure(outcome, new { project = slug, username, userId });
        }

        var verify = await GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/members/all/{userId.Value}", null, cancellationToken).ConfigureAwait(false);
        var removed = GitLabSupport.IsNotFound(verify);
        return VendorJson.Ok(new { action = "remove-member", project = slug, username, userId, verification = new { removed, verified = removed } });
    }

    private async Task<CapabilityResult> ConfigureMirrorAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        string url;
        string direction;
        try
        {
            url = VendorArgs.RequiredString(invocation.Arguments, "url");
            direction = VendorArgs.OptionalEnum(invocation.Arguments, "direction", "pull", "pull", "push");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) || parsedUri.Scheme is not ("https" or "http" or "ssh"))
        {
            return CapabilityResult.Fail("Argument 'url' must be an absolute https, http or ssh URL.", "invalid_arguments");
        }

        var root = invocation.Services.Project.RootPath;
        var basePath = GitLabSupport.ProjectPath(slug!);
        if (direction == "pull")
        {
            var body = new JsonObject
            {
                ["mirror"] = true,
                ["import_url"] = url,
                ["mirror_trigger_builds"] = VendorArgs.OptionalBool(invocation.Arguments, "mirror_trigger_builds", false),
                ["only_mirror_protected_branches"] = VendorArgs.OptionalBool(invocation.Arguments, "only_mirror_protected_branches", false),
                ["mirror_overwrites_diverged_branches"] = VendorArgs.OptionalBool(invocation.Arguments, "mirror_overwrites_diverged_branches", false)
            };
            var outcome = await GitLabSupport.ApiAsync(_cli, root, "PUT", basePath, body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, direction, hint = "Pull mirroring may require a paid GitLab tier or self-managed configuration." });
            }

            var verify = await GitLabSupport.ApiAsync(_cli, root, "GET", basePath, null, cancellationToken).ConfigureAwait(false);
            var configured = verify.Data?["mirror"]?.GetValue<bool>() == true;
            return VendorJson.Ok(new
            {
                action = "configure-mirror",
                project = slug,
                direction,
                urlConfigured = true,
                verification = new { mirrorEnabled = configured, verified = configured },
                warnings = new[] { "The mirror URL may contain credentials; it is intentionally not echoed in this result." }
            });
        }

        var pushBody = new JsonObject
        {
            ["url"] = url,
            ["enabled"] = true,
            ["only_protected_branches"] = VendorArgs.OptionalBool(invocation.Arguments, "only_mirror_protected_branches", false),
            ["keep_divergent_refs"] = !VendorArgs.OptionalBool(invocation.Arguments, "mirror_overwrites_diverged_branches", false)
        };
        var pushOutcome = await GitLabSupport.ApiAsync(_cli, root, "POST", $"{basePath}/remote_mirrors", pushBody, cancellationToken).ConfigureAwait(false);
        if (!pushOutcome.Success)
        {
            return GitLabSupport.Failure(pushOutcome, new { project = slug, direction });
        }

        var mirrorId = pushOutcome.Data?["id"]?.GetValue<int>();
        var list = await GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/remote_mirrors", null, cancellationToken).ConfigureAwait(false);
        var exists = (list.Data as JsonArray ?? []).OfType<JsonObject>().Any(item => item["id"]?.GetValue<int>() == mirrorId);
        return VendorJson.Ok(new
        {
            action = "configure-mirror",
            project = slug,
            direction,
            mirrorId,
            enabled = pushOutcome.Data?["enabled"]?.GetValue<bool>() ?? false,
            verification = new { exists, verified = exists },
            warnings = new[] { "The mirror URL may contain credentials; it is intentionally not echoed in this result." }
        });
    }
}
