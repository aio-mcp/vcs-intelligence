namespace AioMcp.Plugins.VcsIntelligence.GitHub.Capabilities;

/// <summary>
/// Verifies GitHub CLI availability and authentication state. Returns structured availability,
/// authenticated state, version and actionable next steps without failing when gh is missing.
/// </summary>
public sealed class GitHubAuthStatusCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.auth.status";

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubAuthStatusCapability() : this(new GhCli())
    {
    }

    internal GitHubAuthStatusCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitHub authentication status capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Check GitHub CLI Authentication",
        Description = "Checks whether the GitHub CLI (gh) is installed and authenticated, returning version, host/account status and remediation steps. Read-only and never prints tokens.",
        Tags = ["vcs", "github", "auth", "status", "verify", "read"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["auth-status"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-repositories", "vcs-github-procedure-publish-change"],
        InputSchema = JsonNode.Parse("""{"type":"object","properties":{},"additionalProperties":false}""")
    };

    /// <summary>Checks GitHub CLI availability and authentication.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var root = invocation.Services.Project.RootPath;
        var versionTask = _cli.RunAsync(root, ["--version"], null, cancellationToken);
        var statusTask = _cli.RunAsync(root, ["auth", "status"], null, cancellationToken);
        await Task.WhenAll(versionTask, statusTask).ConfigureAwait(false);
        var version = versionTask.Result;
        var status = statusTask.Result;

        var lines = (status.StandardOutput + "\n" + status.StandardError)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(20)
            .ToList();
        var available = status.Started;
        var authenticated = status.Succeeded;
        var steps = new List<string>();
        if (!available)
        {
            steps.Add("Install the GitHub CLI (gh) from https://cli.github.com/ and ensure it is on PATH (or set VCS_GH_EXECUTABLE).");
            steps.Add("Authenticate with gh auth login or provide GH_TOKEN/GITHUB_TOKEN in the environment.");
        }
        else if (!authenticated)
        {
            steps.Add("Run gh auth login in a terminal or set GH_TOKEN/GITHUB_TOKEN for the plugin process.");
        }
        else
        {
            steps.Add("GitHub CLI is ready for vcs.github.* capabilities. Respect branch protection and require explicit approval for destructive actions.");
        }

        return VendorJson.Ok(new
        {
            available,
            authenticated,
            version = version.Succeeded ? version.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() : null,
            host = System.Environment.GetEnvironmentVariable("GH_HOST") ?? "github.com",
            status = lines,
            nextSteps = steps,
            verification = new { available, authenticated }
        });
    }
}

/// <summary>
/// Reads GitHub repository metadata, settings, branches, default branch protection, collaborators and webhooks.
/// Permission-restricted sections are reported as unavailable instead of failing the whole inspection.
/// </summary>
public sealed class GitHubRepositoryInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.repository.inspect";

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubRepositoryInspectCapability() : this(new GhCli())
    {
    }

    internal GitHubRepositoryInspectCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitHub repository inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect GitHub Repository",
        Description = "Reads GitHub repository metadata and settings, branches, default-branch protection, collaborators and webhooks. Resolves the repository from Git remotes via vcs.repository.inspect unless repository is supplied.",
        Tags = ["vcs", "github", "repository", "inspect", "read", "protection", "collaborators", "webhooks"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["github-repository"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-repositories", "vcs-github-procedure-protect-branch"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {
                "repository": { "type": "string", "description": "Optional owner/repo or GitHub URL. Defaults to the repository detected from Git remotes." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Inspects the GitHub repository and selected settings.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var repoOutcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}", null, cancellationToken).ConfigureAwait(false);
        if (!repoOutcome.Success || repoOutcome.Data is not JsonObject repo)
        {
            return GitHubSupport.Failure(repoOutcome, new { repository = slug });
        }

        var defaultBranch = GitHubSupport.GetString(repo, "default_branch");
        var branchesTask = GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/branches?per_page=100", null, cancellationToken);
        var collaboratorsTask = GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/collaborators?per_page=100", null, cancellationToken);
        var hooksTask = GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/hooks?per_page=100", null, cancellationToken);
        var protectionTask = string.IsNullOrWhiteSpace(defaultBranch)
            ? Task.FromResult(new ApiOutcome(false, null, "No default branch.", "no_default_branch"))
            : GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/branches/{Uri.EscapeDataString(defaultBranch)}/protection", null, cancellationToken);
        await Task.WhenAll(branchesTask, collaboratorsTask, hooksTask, protectionTask).ConfigureAwait(false);

        var branches = new List<object>();
        foreach (var item in branchesTask.Result.Data as JsonArray ?? [])
        {
            if (item is JsonObject branch)
            {
                branches.Add(new
                {
                    name = GitHubSupport.GetString(branch, "name"),
                    commit = GitHubSupport.GetString(branch["commit"], "sha"),
                    @protected = branch["protected"]?.GetValue<bool>() ?? false
                });
            }
        }

        object collaborators = collaboratorsTask.Result.Success
            ? new
            {
                available = true,
                items = (collaboratorsTask.Result.Data as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
                {
                    login = GitHubSupport.GetString(item, "login"),
                    roleName = GitHubSupport.GetString(item, "role_name"),
                    type = GitHubSupport.GetString(item, "type")
                }).ToList()
            }
            : new { available = false, reason = collaboratorsTask.Result.Error };

        object webhooks = hooksTask.Result.Success
            ? new
            {
                available = true,
                items = (hooksTask.Result.Data as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
                {
                    id = item["id"]?.GetValue<int>(),
                    url = GitHubSupport.GetString(item["config"], "url"),
                    events = (item["events"] as JsonArray ?? []).Select(value => value?.GetValue<string>()).Where(value => value is not null).ToList(),
                    active = item["active"]?.GetValue<bool>() ?? false
                }).ToList()
            }
            : new { available = false, reason = hooksTask.Result.Error };

        object protection;
        if (protectionTask.Result.Success && protectionTask.Result.Data is JsonObject protectionData)
        {
            var reviews = protectionData["required_pull_request_reviews"] as JsonObject;
            protection = new
            {
                @protected = true,
                branch = defaultBranch,
                requiredStatusChecks = protectionData["required_status_checks"]?.DeepClone(),
                requiredPullRequestReviews = reviews?["required_approving_review_count"]?.GetValue<int>(),
                dismissStaleReviews = reviews?["dismiss_stale_reviews"]?.GetValue<bool>(),
                requireCodeOwnerReviews = reviews?["require_code_owner_reviews"]?.GetValue<bool>(),
                enforceAdmins = protectionData["enforce_admins"]?["enabled"]?.GetValue<bool>(),
                allowForcePushes = protectionData["allow_force_pushes"]?["enabled"]?.GetValue<bool>(),
                allowDeletions = protectionData["allow_deletions"]?.GetValue<bool>() ?? protectionData["allow_deletions"]?["enabled"]?.GetValue<bool>(),
                requiredLinearHistory = protectionData["required_linear_history"]?["enabled"]?.GetValue<bool>(),
                requiredConversationResolution = protectionData["required_conversation_resolution"]?["enabled"]?.GetValue<bool>()
            };
        }
        else
        {
            protection = new { @protected = false, branch = defaultBranch, reason = protectionTask.Result.Success ? null : protectionTask.Result.Error };
        }

        return VendorJson.Ok(new
        {
            repository = new
            {
                slug,
                name = GitHubSupport.GetString(repo, "name"),
                fullName = GitHubSupport.GetString(repo, "full_name"),
                description = GitHubSupport.NullableString(repo, "description"),
                @private = repo["private"]?.GetValue<bool>() ?? false,
                visibility = GitHubSupport.GetString(repo, "visibility"),
                defaultBranch,
                url = GitHubSupport.GetString(repo, "url"),
                htmlUrl = GitHubSupport.GetString(repo, "html_url"),
                @fork = repo["fork"]?.GetValue<bool>() ?? false,
                archived = repo["archived"]?.GetValue<bool>() ?? false,
                hasIssues = repo["has_issues"]?.GetValue<bool>() ?? false,
                hasDiscussions = repo["has_discussions"]?.GetValue<bool>() ?? false,
                hasWiki = repo["has_wiki"]?.GetValue<bool>() ?? false,
                hasPages = repo["has_pages"]?.GetValue<bool>() ?? false,
                allowMergeCommit = repo["allow_merge_commit"]?.GetValue<bool>() ?? false,
                allowSquashMerge = repo["allow_squash_merge"]?.GetValue<bool>() ?? false,
                allowRebaseMerge = repo["allow_rebase_merge"]?.GetValue<bool>() ?? false,
                deleteBranchOnMerge = repo["delete_branch_on_merge"]?.GetValue<bool>() ?? false,
                permissions = repo["permissions"]?.DeepClone()
            },
            branches,
            protection,
            collaborators,
            webhooks,
            verification = new { repositoryFound = true, defaultBranch }
        });
    }
}

/// <summary>
/// Administers GitHub repositories: create or edit repositories and settings, configure the local Git remote
/// through the core VCS capability, manage branch protection, collaborators and repository webhooks.
/// Destructive actions require confirm=true after explicit user approval.
/// </summary>
public sealed class GitHubRepositoryManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.repository.manage";

    private static readonly string[] Actions =
    [
        "create", "edit", "configure-remote", "set-branch-protection", "remove-branch-protection",
        "add-collaborator", "remove-collaborator", "create-webhook", "delete-webhook"
    ];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubRepositoryManageCapability() : this(new GhCli())
    {
    }

    internal GitHubRepositoryManageCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitHub repository administration capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage GitHub Repository",
        Description = "Creates or edits GitHub repositories, configures the local Git remote (reusing vcs.remote.manage), sets or removes branch protection, adds or removes collaborators, and creates or deletes repository webhooks. Destructive actions require confirm=true.",
        Tags = ["vcs", "github", "repository", "branch-protection", "collaborators", "webhooks", "settings", "admin", "write"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["github-repository-admin"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-repositories", "vcs-branch-protection", "vcs-github-procedure-protect-branch"],
        Requires = ["vcs.repository.inspect", "vcs.remote.manage"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["create", "edit", "configure-remote", "set-branch-protection", "remove-branch-protection", "add-collaborator", "remove-collaborator", "create-webhook", "delete-webhook"] },
                "repository": { "type": "string", "description": "owner/repo or GitHub URL; resolved from Git remotes when omitted (not used by create)." },
                "name": { "type": "string", "description": "Repository name for create, collaborator username for add/remove-collaborator." },
                "organization": { "type": "string", "description": "Organization for create; defaults to the authenticated user." },
                "description": { "type": "string", "description": "Repository description for create/edit." },
                "homepage": { "type": "string", "description": "Homepage URL for edit." },
                "private": { "type": "boolean", "description": "For create/edit: private visibility." },
                "visibility": { "type": "string", "enum": ["public", "private", "internal"], "description": "Visibility for edit." },
                "default_branch": { "type": "string", "description": "Default branch name for edit." },
                "has_issues": { "type": "boolean" },
                "has_wiki": { "type": "boolean" },
                "has_discussions": { "type": "boolean" },
                "allow_squash_merge": { "type": "boolean" },
                "allow_merge_commit": { "type": "boolean" },
                "allow_rebase_merge": { "type": "boolean" },
                "delete_branch_on_merge": { "type": "boolean" },
                "archived": { "type": "boolean" },
                "initialize": { "type": "boolean", "description": "For create: initialize with a README (auto_init). Defaults to false." },
                "remote_name": { "type": "string", "description": "For configure-remote: remote name. Defaults to origin." },
                "url": { "type": "string", "description": "For configure-remote/create-webhook: remote or webhook URL." },
                "branch": { "type": "string", "description": "Branch name for branch protection actions." },
                "required_checks": { "oneOf": [{ "type": "string" }, { "type": "array", "items": { "type": "string" } }], "description": "Required status-check context names for set-branch-protection." },
                "required_reviews": { "type": "integer", "minimum": 0, "maximum": 10, "description": "Approving review count; 0 disables PR review requirement. Defaults to 1." },
                "dismiss_stale_reviews": { "type": "boolean", "description": "Defaults to true." },
                "require_code_owner_reviews": { "type": "boolean", "description": "Defaults to false." },
                "require_last_push_approval": { "type": "boolean", "description": "Defaults to false." },
                "enforce_admins": { "type": "boolean", "description": "Defaults to true." },
                "restrict_force_pushes": { "type": "boolean", "description": "Defaults to true." },
                "restrict_deletions": { "type": "boolean", "description": "Defaults to true." },
                "require_conversation_resolution": { "type": "boolean", "description": "Defaults to true." },
                "require_linear_history": { "type": "boolean", "description": "Defaults to false." },
                "permission": { "type": "string", "enum": ["pull", "triage", "push", "maintain", "admin"], "description": "Collaborator permission. Defaults to push." },
                "events": { "oneOf": [{ "type": "string" }, { "type": "array", "items": { "type": "string" } }], "description": "Webhook events. Defaults to push." },
                "content_type": { "type": "string", "enum": ["json", "form"], "description": "Webhook payload content type. Defaults to json." },
                "active": { "type": "boolean", "description": "Webhook active state. Defaults to true." },
                "secret": { "type": "string", "description": "Optional webhook secret; never echoed in results." },
                "hook_id": { "type": "integer", "minimum": 1, "description": "Webhook id for delete-webhook." },
                "confirm": { "type": "boolean", "description": "Explicit user approval required for remove-branch-protection, remove-collaborator and delete-webhook." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested repository administration action.</summary>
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
            "set-branch-protection" => await SetProtectionAsync(invocation, cancellationToken).ConfigureAwait(false),
            "remove-branch-protection" => await RemoveProtectionAsync(invocation, confirm, cancellationToken).ConfigureAwait(false),
            "add-collaborator" => await AddCollaboratorAsync(invocation, cancellationToken).ConfigureAwait(false),
            "remove-collaborator" => await RemoveCollaboratorAsync(invocation, confirm, cancellationToken).ConfigureAwait(false),
            "create-webhook" => await CreateWebhookAsync(invocation, cancellationToken).ConfigureAwait(false),
            "delete-webhook" => await DeleteWebhookAsync(invocation, confirm, cancellationToken).ConfigureAwait(false),
            _ => CapabilityResult.Fail($"Unsupported repository action '{action}'.", "invalid_arguments")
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

        var organization = VendorArgs.OptionalString(invocation.Arguments, "organization")?.Trim();
        var description = VendorArgs.OptionalString(invocation.Arguments, "description");
        var isPrivate = VendorArgs.OptionalBool(invocation.Arguments, "private", true);
        var initialize = VendorArgs.OptionalBool(invocation.Arguments, "initialize", false);
        if (name.Length > 100 || name.Contains('/') || name.Contains(' '))
        {
            return CapabilityResult.Fail("Argument 'name' must be a valid repository name (1-100 characters, no spaces or slashes).", "invalid_arguments");
        }

        var body = new JsonObject { ["name"] = name, ["private"] = isPrivate };
        if (!string.IsNullOrWhiteSpace(description))
        {
            body["description"] = description;
        }

        if (initialize)
        {
            body["auto_init"] = true;
        }

        var endpoint = string.IsNullOrWhiteSpace(organization) ? "user/repos" : $"orgs/{Uri.EscapeDataString(organization)}/repos";
        var outcome = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "POST", endpoint, body, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success || outcome.Data is not JsonObject created)
        {
            return GitHubSupport.Failure(outcome, new { repositoryName = name, organization });
        }

        var slug = GitHubSupport.GetString(created, "full_name");
        return VendorJson.Ok(new
        {
            action = "create",
            repository = slug,
            htmlUrl = GitHubSupport.GetString(created, "html_url"),
            @private = created["private"]?.GetValue<bool>() ?? false,
            defaultBranch = GitHubSupport.GetString(created, "default_branch"),
            verification = new { created = !string.IsNullOrWhiteSpace(slug), slug },
            nextSteps = new[]
            {
                "Use action=configure-remote to point the local origin at the new repository.",
                "Protect the default branch with action=set-branch-protection before enabling collaborators."
            }
        });
    }

    private async Task<CapabilityResult> EditAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var body = new JsonObject();
        foreach (var key in new[] { "description", "homepage", "default_branch" })
        {
            var value = VendorArgs.OptionalString(invocation.Arguments, key);
            if (value is not null)
            {
                body[key] = value;
            }
        }

        var visibility = VendorArgs.OptionalString(invocation.Arguments, "visibility");
        if (!string.IsNullOrWhiteSpace(visibility))
        {
            if (visibility is not ("public" or "private" or "internal"))
            {
                return CapabilityResult.Fail("Argument 'visibility' must be public, private or internal.", "invalid_arguments");
            }

            body["visibility"] = visibility;
        }

        foreach (var key in new[] { "private", "has_issues", "has_wiki", "has_discussions", "allow_squash_merge", "allow_merge_commit", "allow_rebase_merge", "delete_branch_on_merge", "archived" })
        {
            if (invocation.Arguments.TryGetProperty(key, out var raw) && raw.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                body[key] = raw.GetBoolean();
            }
        }

        if (body.Count == 0)
        {
            return CapabilityResult.Fail("No settings were provided to update. Supply at least one editable repository setting.", "invalid_arguments");
        }

        var outcome = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "PATCH", $"repos/{slug}", body, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success || outcome.Data is not JsonObject updated)
        {
            return GitHubSupport.Failure(outcome, new { repository = slug });
        }

        return VendorJson.Ok(new
        {
            action = "edit",
            repository = slug,
            updatedFields = body.Select(pair => pair.Key).ToList(),
            settings = new
            {
                description = GitHubSupport.NullableString(updated, "description"),
                homepage = GitHubSupport.NullableString(updated, "homepage"),
                defaultBranch = GitHubSupport.GetString(updated, "default_branch"),
                visibility = GitHubSupport.GetString(updated, "visibility"),
                @private = updated["private"]?.GetValue<bool>() ?? false,
                archived = updated["archived"]?.GetValue<bool>() ?? false
            },
            verification = new { updated = true, repository = slug, updatedFields = body.Select(pair => pair.Key).ToList() }
        });
    }

    private async Task<CapabilityResult> ConfigureRemoteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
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
        url = string.IsNullOrWhiteSpace(url) ? $"https://github.com/{slug}.git" : url;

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
            repository = slug,
            remoteName,
            url,
            remoteAction = exists ? "set-url" : "add",
            remote = coreResult.Output?["remote"]?.DeepClone(),
            verification = new { configured = true, remoteName, url, alreadyExisted = exists }
        });
    }

    private async Task<CapabilityResult> SetProtectionAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        string branch;
        IReadOnlyList<string> checks;
        int reviews;
        try
        {
            branch = VendorArgs.RequiredString(invocation.Arguments, "branch");
            checks = VendorArgs.OptionalStringList(invocation.Arguments, "required_checks");
            reviews = VendorArgs.OptionalInt(invocation.Arguments, "required_reviews", 1, 0, 10);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var body = new JsonObject
        {
            ["required_status_checks"] = checks.Count > 0
                ? new JsonObject { ["strict"] = true, ["contexts"] = new JsonArray(checks.Select(check => (JsonNode?)JsonValue.Create(check)).ToArray()) }
                : null,
            ["enforce_admins"] = VendorArgs.OptionalBool(invocation.Arguments, "enforce_admins", true),
            ["required_pull_request_reviews"] = reviews > 0
                ? new JsonObject
                {
                    ["dismiss_stale_reviews"] = VendorArgs.OptionalBool(invocation.Arguments, "dismiss_stale_reviews", true),
                    ["require_code_owner_reviews"] = VendorArgs.OptionalBool(invocation.Arguments, "require_code_owner_reviews", false),
                    ["required_approving_review_count"] = reviews,
                    ["require_last_push_approval"] = VendorArgs.OptionalBool(invocation.Arguments, "require_last_push_approval", false)
                }
                : null,
            ["restrictions"] = null,
            ["required_linear_history"] = new JsonObject { ["enabled"] = VendorArgs.OptionalBool(invocation.Arguments, "require_linear_history", false) },
            ["allow_force_pushes"] = new JsonObject { ["enabled"] = !VendorArgs.OptionalBool(invocation.Arguments, "restrict_force_pushes", true) },
            ["allow_deletions"] = new JsonObject { ["enabled"] = !VendorArgs.OptionalBool(invocation.Arguments, "restrict_deletions", true) },
            ["required_conversation_resolution"] = new JsonObject { ["enabled"] = VendorArgs.OptionalBool(invocation.Arguments, "require_conversation_resolution", true) }
        };

        var endpoint = $"repos/{slug}/branches/{Uri.EscapeDataString(branch)}/protection";
        var outcome = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "PUT", endpoint, body, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            return GitHubSupport.Failure(outcome, new { repository = slug, branch, hint = "Branch protection changes usually require repository admin permission." });
        }

        var verify = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "GET", endpoint, null, cancellationToken).ConfigureAwait(false);
        return VendorJson.Ok(new
        {
            action = "set-branch-protection",
            repository = slug,
            branch,
            requiredStatusChecks = checks,
            requiredReviews = reviews,
            enforceAdmins = VendorArgs.OptionalBool(invocation.Arguments, "enforce_admins", true),
            restrictForcePushes = VendorArgs.OptionalBool(invocation.Arguments, "restrict_force_pushes", true),
            restrictDeletions = VendorArgs.OptionalBool(invocation.Arguments, "restrict_deletions", true),
            verification = new
            {
                protectedBranch = verify.Success,
                branch,
                verified = verify.Success,
                evidence = verify.Success ? null : verify.Error
            }
        });
    }

    private async Task<CapabilityResult> RemoveProtectionAsync(CapabilityInvocation invocation, bool confirm, CancellationToken cancellationToken)
    {
        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Removing branch protection exposes the branch to unreviewed pushes, force pushes and deletion. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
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

        var endpoint = $"repos/{slug}/branches/{Uri.EscapeDataString(branch)}/protection";
        var outcome = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "DELETE", endpoint, null, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            return GitHubSupport.Failure(outcome, new { repository = slug, branch });
        }

        var verify = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "GET", endpoint, null, cancellationToken).ConfigureAwait(false);
        var removed = !verify.Success && (verify.Error?.Contains("404", StringComparison.Ordinal) ?? false);
        return VendorJson.Ok(new
        {
            action = "remove-branch-protection",
            repository = slug,
            branch,
            verification = new { removed, verified = removed }
        });
    }

    private async Task<CapabilityResult> AddCollaboratorAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        string username;
        string permission;
        try
        {
            username = VendorArgs.RequiredString(invocation.Arguments, "name");
            permission = VendorArgs.OptionalEnum(invocation.Arguments, "permission", "push", "pull", "triage", "push", "maintain", "admin");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var endpoint = $"repos/{slug}/collaborators/{Uri.EscapeDataString(username)}";
        var outcome = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "PUT", endpoint, new JsonObject { ["permission"] = permission }, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            return GitHubSupport.Failure(outcome, new { repository = slug, username, permission });
        }

        var verify = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "GET", $"{endpoint}/permission", null, cancellationToken).ConfigureAwait(false);
        var actualPermission = verify.Success ? GitHubSupport.GetString(verify.Data, "permission") : null;
        return VendorJson.Ok(new
        {
            action = "add-collaborator",
            repository = slug,
            username,
            requestedPermission = permission,
            invitationCreated = outcome.Data?["id"] is not null,
            verification = new
            {
                effectivePermission = actualPermission,
                verified = verify.Success
            }
        });
    }

    private async Task<CapabilityResult> RemoveCollaboratorAsync(CapabilityInvocation invocation, bool confirm, CancellationToken cancellationToken)
    {
        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Removing a collaborator revokes their access to the repository. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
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

        var endpoint = $"repos/{slug}/collaborators/{Uri.EscapeDataString(username)}";
        var outcome = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "DELETE", endpoint, null, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            return GitHubSupport.Failure(outcome, new { repository = slug, username });
        }

        var verify = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "GET", $"{endpoint}/permission", null, cancellationToken).ConfigureAwait(false);
        var removed = !verify.Success && (verify.Error?.Contains("404", StringComparison.Ordinal) ?? false);
        return VendorJson.Ok(new
        {
            action = "remove-collaborator",
            repository = slug,
            username,
            verification = new { removed, verified = removed }
        });
    }

    private async Task<CapabilityResult> CreateWebhookAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        string url;
        string contentType;
        try
        {
            url = VendorArgs.RequiredString(invocation.Arguments, "url");
            contentType = VendorArgs.OptionalEnum(invocation.Arguments, "content_type", "json", "json", "form");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) || parsedUri.Scheme is not ("https" or "http"))
        {
            return CapabilityResult.Fail("Argument 'url' must be an absolute http(s) URL.", "invalid_arguments");
        }

        var events = VendorArgs.OptionalStringList(invocation.Arguments, "events");
        if (events.Count == 0)
        {
            events = ["push"];
        }

        var config = new JsonObject
        {
            ["url"] = url,
            ["content_type"] = contentType,
            ["insecure_ssl"] = "0"
        };
        var secret = VendorArgs.OptionalString(invocation.Arguments, "secret");
        if (!string.IsNullOrWhiteSpace(secret))
        {
            config["secret"] = secret;
        }

        var body = new JsonObject
        {
            ["name"] = "web",
            ["active"] = VendorArgs.OptionalBool(invocation.Arguments, "active", true),
            ["events"] = new JsonArray(events.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray()),
            ["config"] = config
        };
        var outcome = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "POST", $"repos/{slug}/hooks", body, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success || outcome.Data is not JsonObject created)
        {
            return GitHubSupport.Failure(outcome, new { repository = slug, url });
        }

        var id = created["id"]?.GetValue<int>();
        var verify = id is null
            ? new ApiOutcome(false, null, "Webhook id missing from response.", "github_api_invalid_response")
            : await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "GET", $"repos/{slug}/hooks/{id}", null, cancellationToken).ConfigureAwait(false);
        return VendorJson.Ok(new
        {
            action = "create-webhook",
            repository = slug,
            hookId = id,
            url,
            events,
            active = created["active"]?.GetValue<bool>() ?? false,
            verification = new { created = id is not null, exists = verify.Success, hookId = id }
        });
    }

    private async Task<CapabilityResult> DeleteWebhookAsync(CapabilityInvocation invocation, bool confirm, CancellationToken cancellationToken)
    {
        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Deleting a webhook stops integrations from receiving repository events. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        int hookId;
        try
        {
            hookId = VendorArgs.OptionalInt(invocation.Arguments, "hook_id", 0, 1, int.MaxValue);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (hookId == 0)
        {
            return CapabilityResult.Fail("Argument 'hook_id' is required for delete-webhook.", "invalid_arguments");
        }

        var endpoint = $"repos/{slug}/hooks/{hookId}";
        var outcome = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "DELETE", endpoint, null, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            return GitHubSupport.Failure(outcome, new { repository = slug, hookId });
        }

        var verify = await GitHubSupport.ApiAsync(_cli, invocation.Services.Project.RootPath, "GET", endpoint, null, cancellationToken).ConfigureAwait(false);
        var deleted = !verify.Success && (verify.Error?.Contains("404", StringComparison.Ordinal) ?? false);
        return VendorJson.Ok(new
        {
            action = "delete-webhook",
            repository = slug,
            hookId,
            verification = new { deleted, verified = deleted }
        });
    }
}
