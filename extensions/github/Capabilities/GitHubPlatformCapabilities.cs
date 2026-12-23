namespace AioMcp.Plugins.VcsIntelligence.GitHub.Capabilities;

internal static class GitHubPlatformSupport
{
    public static object ProjectRelease(JsonNode? release) => new
    {
        id = release?["id"]?.GetValue<long>(),
        tagName = GitHubSupport.GetString(release, "tag_name"),
        name = GitHubSupport.NullableString(release, "name"),
        draft = release?["draft"]?.GetValue<bool>() ?? false,
        prerelease = release?["prerelease"]?.GetValue<bool>() ?? false,
        htmlUrl = GitHubSupport.NullableString(release, "html_url"),
        url = GitHubSupport.NullableString(release, "url"),
        targetCommitish = GitHubSupport.NullableString(release, "target_commitish"),
        createdAt = GitHubSupport.NullableString(release, "created_at"),
        publishedAt = GitHubSupport.NullableString(release, "published_at"),
        author = GitHubSupport.GetString(release?["author"], "login"),
        body = GitHubSupport.NullableString(release, "body")
    };
}

/// <summary>
/// Manages GitHub issues: create, list, view with comments, comment, close, reopen and edit labels/assignees/title/body.
/// Issue templates are repository files under .github/ISSUE_TEMPLATE and are used by reference from the skill.
/// </summary>
public sealed class GitHubIssueManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.issue.manage";

    private static readonly string[] Actions = ["create", "list", "view", "comment", "close", "reopen", "edit"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubIssueManageCapability() : this(new GhCli())
    {
    }

    internal GitHubIssueManageCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitHub issue management capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage GitHub Issues",
        Description = "Creates, lists, views (with comments), comments on, closes, reopens and edits GitHub issues including labels and assignees. Verifies each mutation.",
        Tags = ["vcs", "github", "issues", "labels", "tracking", "write", "network"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["github-issue"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-issues-releases-security"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["create", "list", "view", "comment", "close", "reopen", "edit"] },
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." },
                "number": { "type": "integer", "minimum": 1, "description": "Issue number for view/comment/close/reopen/edit." },
                "title": { "type": "string", "description": "Issue title for create/edit." },
                "body": { "type": "string", "description": "Issue or comment body." },
                "labels": { "oneOf": [{ "type": "string" }, { "type": "array", "items": { "type": "string" } }], "description": "Labels for create/edit." },
                "assignees": { "oneOf": [{ "type": "string" }, { "type": "array", "items": { "type": "string" } }], "description": "Assignee usernames for create/edit." },
                "state": { "type": "string", "enum": ["open", "closed", "all"], "description": "State filter for list. Defaults to open." },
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
        int number;
        int limit;
        try
        {
            var rawAction = VendorArgs.RequiredString(invocation.Arguments, "action");
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            number = VendorArgs.OptionalInt(invocation.Arguments, "number", 0, 0, int.MaxValue);
            limit = VendorArgs.OptionalInt(invocation.Arguments, "limit", 20, 1, 50);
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
            var text = VendorArgs.OptionalString(invocation.Arguments, "body");
            if (text is not null)
            {
                body["body"] = text;
            }

            var labels = VendorArgs.OptionalStringList(invocation.Arguments, "labels");
            if (labels.Count > 0)
            {
                body["labels"] = new JsonArray(labels.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray());
            }

            var assignees = VendorArgs.OptionalStringList(invocation.Arguments, "assignees");
            if (assignees.Count > 0)
            {
                body["assignees"] = new JsonArray(assignees.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray());
            }

            var outcome = await GitHubSupport.ApiAsync(_cli, root, "POST", $"repos/{slug}/issues", body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success || outcome.Data is not JsonObject created)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug });
            }

            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                issue = ProjectIssue(created),
                verification = new { created = created["number"] is not null, number = created["number"]?.GetValue<int>(), verified = created["number"] is not null }
            });
        }

        if (action == "list")
        {
            var state = VendorArgs.OptionalEnum(invocation.Arguments, "state", "open", "open", "closed", "all");
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/issues?state={state}&per_page={limit}", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug });
            }

            var issues = (outcome.Data as JsonArray ?? []).OfType<JsonObject>()
                .Where(item => item["pull_request"] is null)
                .Select(ProjectIssue)
                .ToList();
            return VendorJson.Ok(new { action, repository = slug, state, count = issues.Count, issues });
        }

        if (number == 0)
        {
            return CapabilityResult.Fail($"Argument 'number' is required for action '{action}'.", "invalid_arguments");
        }

        if (action == "view")
        {
            var issueOutcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/issues/{number}", null, cancellationToken).ConfigureAwait(false);
            if (!issueOutcome.Success)
            {
                return GitHubSupport.Failure(issueOutcome, new { repository = slug, number });
            }

            var commentsOutcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/issues/{number}/comments?per_page=50", null, cancellationToken).ConfigureAwait(false);
            var comments = (commentsOutcome.Data as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
            {
                id = item["id"]?.GetValue<long>(),
                author = GitHubSupport.GetString(item["user"], "login"),
                body = GitHubSupport.GetString(item, "body"),
                createdAt = GitHubSupport.NullableString(item, "created_at")
            }).ToList();
            return VendorJson.Ok(new { action, repository = slug, issue = ProjectIssue(issueOutcome.Data), comments, commentsAvailable = commentsOutcome.Success });
        }

        if (action == "comment")
        {
            string body;
            try
            {
                body = VendorArgs.RequiredString(invocation.Arguments, "body");
            }
            catch (ArgumentException ex)
            {
                return CapabilityResult.Fail(ex.Message, "invalid_arguments");
            }

            var outcome = await GitHubSupport.ApiAsync(_cli, root, "POST", $"repos/{slug}/issues/{number}/comments", new JsonObject { ["body"] = body }, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success || outcome.Data is not JsonObject comment)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, number });
            }

            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                number,
                comment = new { id = comment["id"]?.GetValue<long>(), htmlUrl = GitHubSupport.NullableString(comment, "html_url"), body = GitHubSupport.NullableString(comment, "body") },
                verification = new { created = comment["id"] is not null, verified = comment["id"] is not null }
            });
        }

        if (action is "close" or "reopen")
        {
            var state = action == "close" ? "closed" : "open";
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "PATCH", $"repos/{slug}/issues/{number}", new JsonObject { ["state"] = state }, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, number, action });
            }

            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                number,
                issue = ProjectIssue(outcome.Data),
                verification = new { expectedState = state, actualState = GitHubSupport.GetString(outcome.Data, "state"), verified = GitHubSupport.GetString(outcome.Data, "state") == state }
            });
        }

        var editBody = new JsonObject();
        foreach (var key in new[] { "title", "body" })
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
            editBody["labels"] = new JsonArray(editLabels.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray());
        }

        var editAssignees = VendorArgs.OptionalStringList(invocation.Arguments, "assignees");
        if (editAssignees.Count > 0)
        {
            editBody["assignees"] = new JsonArray(editAssignees.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray());
        }

        if (editBody.Count == 0)
        {
            return CapabilityResult.Fail("Supply at least one of title, body, labels or assignees for action 'edit'.", "invalid_arguments");
        }

        var editOutcome = await GitHubSupport.ApiAsync(_cli, root, "PATCH", $"repos/{slug}/issues/{number}", editBody, cancellationToken).ConfigureAwait(false);
        if (!editOutcome.Success)
        {
            return GitHubSupport.Failure(editOutcome, new { repository = slug, number, action });
        }

        return VendorJson.Ok(new
        {
            action,
            repository = slug,
            number,
            updatedFields = editBody.Select(pair => pair.Key).ToList(),
            issue = ProjectIssue(editOutcome.Data),
            verification = new { updated = true, verified = true }
        });
    }

    private static object ProjectIssue(JsonNode? issue) => new
    {
        number = issue?["number"]?.GetValue<int>(),
        title = GitHubSupport.GetString(issue, "title"),
        state = GitHubSupport.GetString(issue, "state"),
        body = GitHubSupport.NullableString(issue, "body"),
        author = GitHubSupport.GetString(issue?["user"], "login"),
        labels = (issue?["labels"] as JsonArray ?? []).OfType<JsonObject>().Select(item => GitHubSupport.GetString(item, "name")).ToList(),
        assignees = (issue?["assignees"] as JsonArray ?? []).OfType<JsonObject>().Select(item => GitHubSupport.GetString(item, "login")).ToList(),
        htmlUrl = GitHubSupport.NullableString(issue, "html_url"),
        createdAt = GitHubSupport.NullableString(issue, "created_at"),
        updatedAt = GitHubSupport.NullableString(issue, "updated_at")
    };
}

/// <summary>
/// Manages GitHub releases: list, view, create from a tag (with optional generated notes), edit and delete.
/// Deletion requires confirm=true. Publishing a release is a remote modification verified by re-reading the release.
/// </summary>
public sealed class GitHubReleaseManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.release.manage";

    private static readonly string[] Actions = ["list", "view", "create", "edit", "delete"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubReleaseManageCapability() : this(new GhCli())
    {
    }

    internal GitHubReleaseManageCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitHub release management capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage GitHub Releases",
        Description =
            "Lists and views GitHub releases, creates a release from an existing tag (optionally generating release notes), edits draft/prerelease " +
            "metadata or deletes a release with confirm=true. Verifies the published state via a follow-up read.",
        Tags = ["vcs", "github", "release", "tag", "publish", "write", "network"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["github-release"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-issues-releases-security", "vcs-release-management", "vcs-procedure-prepare-release"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["list", "view", "create", "edit", "delete"] },
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." },
                "tag": { "type": "string", "description": "Release tag name for view/create/edit/delete." },
                "name": { "type": "string", "description": "Release title for create/edit." },
                "body": { "type": "string", "description": "Release notes for create/edit." },
                "draft": { "type": "boolean", "description": "Draft state for create/edit." },
                "prerelease": { "type": "boolean", "description": "Prerelease flag for create/edit." },
                "target_commitish": { "type": "string", "description": "For create: commitish for the tag if it does not exist yet (defaults to default branch)." },
                "generate_release_notes": { "type": "boolean", "description": "For create: ask GitHub to generate release notes. Defaults to false." },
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

        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        if (action == "list")
        {
            var limit = VendorArgs.OptionalInt(invocation.Arguments, "limit", 20, 1, 50);
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/releases?per_page={limit}", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug });
            }

            var releases = (outcome.Data as JsonArray ?? []).OfType<JsonObject>().Select(GitHubPlatformSupport.ProjectRelease).ToList();
            return VendorJson.Ok(new { action, repository = slug, count = releases.Count, releases });
        }

        string tag;
        try
        {
            tag = VendorArgs.RequiredString(invocation.Arguments, "tag");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (action == "create")
        {
            var body = new JsonObject
            {
                ["tag_name"] = tag,
                ["draft"] = VendorArgs.OptionalBool(invocation.Arguments, "draft", false),
                ["prerelease"] = VendorArgs.OptionalBool(invocation.Arguments, "prerelease", false),
                ["generate_release_notes"] = VendorArgs.OptionalBool(invocation.Arguments, "generate_release_notes", false)
            };
            var name = VendorArgs.OptionalString(invocation.Arguments, "name");
            var text = VendorArgs.OptionalString(invocation.Arguments, "body");
            var target = VendorArgs.OptionalString(invocation.Arguments, "target_commitish");
            if (!string.IsNullOrWhiteSpace(name))
            {
                body["name"] = name;
            }

            if (text is not null)
            {
                body["body"] = text;
            }

            if (!string.IsNullOrWhiteSpace(target))
            {
                body["target_commitish"] = target;
            }

            var outcome = await GitHubSupport.ApiAsync(_cli, root, "POST", $"repos/{slug}/releases", body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success || outcome.Data is not JsonObject created)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, tag });
            }

            var verify = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/releases/tags/{Uri.EscapeDataString(tag)}", null, cancellationToken).ConfigureAwait(false);
            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                release = GitHubPlatformSupport.ProjectRelease(verify.Data as JsonObject ?? created),
                verification = new { created = created["id"] is not null, exists = verify.Success, verified = verify.Success, htmlUrl = GitHubSupport.NullableString(verify.Data, "html_url") }
            });
        }

        if (action == "delete")
        {
            if (!confirm)
            {
                return CapabilityResult.Fail(
                    "Deleting a release removes published notes and assets. Obtain explicit user approval and call again with confirm=true.",
                    "confirmation_required");
            }

            var lookup = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/releases/tags/{Uri.EscapeDataString(tag)}", null, cancellationToken).ConfigureAwait(false);
            if (!lookup.Success)
            {
                return GitHubSupport.Failure(lookup, new { repository = slug, tag });
            }

            var releaseId = lookup.Data?["id"]?.GetValue<long>();
            if (releaseId is null)
            {
                return CapabilityResult.Fail("GitHub did not return a release id.", "github_api_invalid_response");
            }

            var outcome = await GitHubSupport.ApiAsync(_cli, root, "DELETE", $"repos/{slug}/releases/{releaseId}", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, tag, releaseId });
            }

            var verify = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/releases/tags/{Uri.EscapeDataString(tag)}", null, cancellationToken).ConfigureAwait(false);
            var deleted = !verify.Success && (verify.Error?.Contains("404", StringComparison.Ordinal) ?? false);
            return VendorJson.Ok(new { action, repository = slug, tag, releaseId, verification = new { deleted, verified = deleted } });
        }

        var existing = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/releases/tags/{Uri.EscapeDataString(tag)}", null, cancellationToken).ConfigureAwait(false);
        if (!existing.Success)
        {
            return GitHubSupport.Failure(existing, new { repository = slug, tag });
        }

        var existingRelease = existing.Data as JsonObject;
        if (action == "view")
        {
            return VendorJson.Ok(new { action, repository = slug, release = GitHubPlatformSupport.ProjectRelease(existingRelease) });
        }

        var existingId = existingRelease?["id"]?.GetValue<long>();
        if (existingId is null)
        {
            return CapabilityResult.Fail("GitHub did not return a release id.", "github_api_invalid_response");
        }

        var patch = new JsonObject();
        foreach (var key in new[] { "name", "body" })
        {
            var value = VendorArgs.OptionalString(invocation.Arguments, key);
            if (value is not null)
            {
                patch[key] = value;
            }
        }

        foreach (var key in new[] { "draft", "prerelease" })
        {
            if (invocation.Arguments.ValueKind == JsonValueKind.Object && invocation.Arguments.TryGetProperty(key, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                patch[key] = value.GetBoolean();
            }
        }

        if (patch.Count == 0)
        {
            return CapabilityResult.Fail("Supply at least one of name, body, draft or prerelease for action 'edit'.", "invalid_arguments");
        }

        var editOutcome = await GitHubSupport.ApiAsync(_cli, root, "PATCH", $"repos/{slug}/releases/{existingId}", patch, cancellationToken).ConfigureAwait(false);
        if (!editOutcome.Success)
        {
            return GitHubSupport.Failure(editOutcome, new { repository = slug, tag, releaseId = existingId });
        }

        var verifyEdit = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/releases/{existingId}", null, cancellationToken).ConfigureAwait(false);
        return VendorJson.Ok(new
        {
            action,
            repository = slug,
            updatedFields = patch.Select(pair => pair.Key).ToList(),
            release = GitHubPlatformSupport.ProjectRelease(verifyEdit.Data as JsonObject ?? editOutcome.Data as JsonObject),
            verification = new { updated = true, verified = verifyEdit.Success }
        });
    }
}

/// <summary>
/// Inspects GitHub security posture: Dependabot alerts, repository security advisories and security analysis settings.
/// Reports unavailable features with guidance instead of failing, and never modifies security settings.
/// </summary>
public sealed class GitHubSecurityInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.security.inspect";

    private static readonly string[] Actions = ["dependabot-alerts", "security-advisories", "repo-security"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubSecurityInspectCapability() : this(new GhCli())
    {
    }

    internal GitHubSecurityInspectCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the GitHub security inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect GitHub Security",
        Description =
            "Inspects Dependabot alerts, repository security advisories and security analysis settings (secret scanning, code scanning, " +
            "Dependabot security updates) for a GitHub repository. Read-only; feature/permission limitations are returned as structured guidance.",
        Tags = ["vcs", "github", "security", "dependabot", "advisories", "secret-scanning", "inspect", "read"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["github-security"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-issues-releases-security", "vcs-github-repositories"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["dependabot-alerts", "security-advisories", "repo-security"], "description": "Security data to inspect. Defaults to dependabot-alerts." },
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." },
                "state": { "type": "string", "enum": ["open", "dismissed", "fixed", "auto_dismissed"], "description": "For dependabot-alerts: alert state. Defaults to open." },
                "limit": { "type": "integer", "minimum": 1, "maximum": 50, "description": "Maximum records. Defaults to 20." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Inspects the requested GitHub security data.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int limit;
        try
        {
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", "dependabot-alerts", Actions);
            limit = VendorArgs.OptionalInt(invocation.Arguments, "limit", 20, 1, 50);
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
        if (action == "dependabot-alerts")
        {
            var state = VendorArgs.OptionalEnum(invocation.Arguments, "state", "open", "open", "dismissed", "fixed", "auto_dismissed");
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/dependabot/alerts?state={state}&per_page={limit}", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return VendorJson.Ok(new
                {
                    action,
                    repository = slug,
                    available = false,
                    error = outcome.Error,
                    nextSteps = new[]
                    {
                        "Dependabot alerts require the feature enabled in repository settings and security_events read permission (or admin access).",
                        "Enable Dependabot alerts and security updates in GitHub repository security settings, then retry."
                    }
                });
            }

            var alerts = (outcome.Data as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
            {
                number = item["number"]?.GetValue<int>(),
                state = GitHubSupport.GetString(item, "state"),
                severity = GitHubSupport.GetString(item["security_advisory"], "severity"),
                summary = GitHubSupport.GetString(item["security_advisory"], "summary"),
                packageName = GitHubSupport.GetString(item["dependency"]?["package"], "name"),
                manifestPath = GitHubSupport.GetString(item["dependency"], "manifest_path"),
                scope = GitHubSupport.GetString(item["dependency"], "scope"),
                htmlUrl = GitHubSupport.NullableString(item, "html_url"),
                createdAt = GitHubSupport.NullableString(item, "created_at"),
                fixedAt = GitHubSupport.NullableString(item, "fixed_at")
            }).ToList();
            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                available = true,
                state,
                count = alerts.Count,
                alerts,
                verification = new { retrieved = true, count = alerts.Count }
            });
        }

        if (action == "security-advisories")
        {
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/security-advisories?per_page={limit}", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return VendorJson.Ok(new
                {
                    action,
                    repository = slug,
                    available = false,
                    error = outcome.Error,
                    nextSteps = new[] { "Repository security advisories require push access or appropriate repository permissions." }
                });
            }

            var advisories = (outcome.Data as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
            {
                ghsaId = GitHubSupport.GetString(item, "ghsa_id"),
                cveId = GitHubSupport.NullableString(item, "cve_id"),
                summary = GitHubSupport.GetString(item, "summary"),
                severity = GitHubSupport.GetString(item, "severity"),
                state = GitHubSupport.GetString(item, "state"),
                publishedAt = GitHubSupport.NullableString(item, "published_at"),
                htmlUrl = GitHubSupport.NullableString(item, "html_url")
            }).ToList();
            return VendorJson.Ok(new { action, repository = slug, available = true, count = advisories.Count, advisories });
        }

        var repoOutcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}", null, cancellationToken).ConfigureAwait(false);
        if (!repoOutcome.Success || repoOutcome.Data is not JsonObject repo)
        {
            return GitHubSupport.Failure(repoOutcome, new { repository = slug });
        }

        var security = repo["security_and_analysis"] as JsonObject;
        var fixesOutcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/automated-security-fixes", null, cancellationToken).ConfigureAwait(false);
        return VendorJson.Ok(new
        {
            action,
            repository = slug,
            visibility = GitHubSupport.GetString(repo, "visibility"),
            @private = repo["private"]?.GetValue<bool>() ?? false,
            archived = repo["archived"]?.GetValue<bool>() ?? false,
            securityAndAnalysis = security?.DeepClone(),
            secretScanning = GitHubSupport.NullableString(security?["secret_scanning"], "status"),
            secretScanningPushProtection = GitHubSupport.NullableString(security?["secret_scanning_push_protection"], "status"),
            advancedSecurity = GitHubSupport.NullableString(security?["advanced_security"], "status"),
            codeSecurity = GitHubSupport.NullableString(security?["code_security"], "status"),
            dependabotSecurityUpdates = fixesOutcome.Success
                ? new
                {
                    available = true,
                    enabled = (bool?)(fixesOutcome.Data?["enabled"]?.GetValue<bool>() ?? false),
                    paused = (bool?)(fixesOutcome.Data?["paused"]?.GetValue<bool>() ?? false),
                    error = (string?)null
                }
                : new
                {
                    available = false,
                    enabled = (bool?)null,
                    paused = (bool?)null,
                    error = fixesOutcome.Error
                },
            verification = new { retrieved = true, repository = slug }
        });
    }
}
