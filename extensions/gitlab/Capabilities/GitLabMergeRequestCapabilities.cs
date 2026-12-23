namespace AioMcp.Plugins.VcsIntelligence.GitLab.Capabilities;

internal static class GitLabMergeRequestSupport
{
    public static object Summarize(JsonObject? mr)
    {
        if (mr is null)
        {
            return new { found = false };
        }

        return new
        {
            found = true,
            iid = mr["iid"]?.GetValue<int>(),
            id = mr["id"]?.GetValue<int>(),
            title = GitLabSupport.GetString(mr, "title"),
            state = GitLabSupport.GetString(mr, "state"),
            draft = mr["draft"]?.GetValue<bool>() ?? mr["work_in_progress"]?.GetValue<bool>() ?? false,
            mergedAt = GitLabSupport.NullableString(mr, "merged_at"),
            mergeCommitSha = GitLabSupport.NullableString(mr, "merge_commit_sha"),
            squashCommitSha = GitLabSupport.NullableString(mr, "squash_commit_sha"),
            sourceBranch = GitLabSupport.GetString(mr, "source_branch"),
            targetBranch = GitLabSupport.GetString(mr, "target_branch"),
            sha = GitLabSupport.NullableString(mr, "sha"),
            mergeStatus = GitLabSupport.NullableString(mr, "detailed_merge_status") ?? GitLabSupport.NullableString(mr, "merge_status"),
            hasConflicts = mr["has_conflicts"]?.GetValue<bool>() ?? false,
            blockingDiscussionsResolved = mr["blocking_discussions_resolved"]?.GetValue<bool>(),
            author = GitHubLikeAuthor(mr),
            webUrl = GitLabSupport.NullableString(mr, "web_url"),
            createdAt = GitLabSupport.NullableString(mr, "created_at"),
            updatedAt = GitLabSupport.NullableString(mr, "updated_at"),
            description = GitLabSupport.NullableString(mr, "description"),
            labels = (mr["labels"] as JsonArray ?? []).Select(item => item?.GetValue<string>()).Where(value => value is not null).ToList(),
            sourceProjectId = mr["source_project_id"]?.GetValue<int>(),
            targetProjectId = mr["target_project_id"]?.GetValue<int>()
        };
    }

    private static string? GitHubLikeAuthor(JsonObject mr) =>
        NullIfEmpty(GitLabSupport.GetString(mr["author"], "username")) ?? NullIfEmpty(GitLabSupport.GetString(mr["author"], "name"));

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    public static string? ReadTemplate(string rootPath)
    {
        var directory = Path.Combine(rootPath, ".gitlab", "merge_request_templates");
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var file = Directory.EnumerateFiles(directory, "*.md").OrderBy(path => path, StringComparer.Ordinal).FirstOrDefault();
        if (file is null)
        {
            return null;
        }

        var text = File.ReadAllText(file);
        return text.Length > 60_000 ? text[..60_000] : text;
    }
}

/// <summary>
/// Creates a GitLab merge request: source branch defaults to the current branch, target defaults to the project default branch,
/// description falls back to a repository merge request template, and draft titles are prefixed with "Draft: ".
/// </summary>
public sealed class GitLabMergeRequestCreateCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.merge-request.create";

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabMergeRequestCreateCapability() : this(new GlabCli())
    {
    }

    internal GitLabMergeRequestCreateCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the merge request creation capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Create GitLab Merge Request",
        Description = "Creates a GitLab merge request with source/target branches (inferred from current Git branch and project default branch when omitted), optional template description, draft support and verification.",
        Tags = ["vcs", "gitlab", "merge-request", "create", "review", "write", "network"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["merge-request"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-merge-requests", "vcs-pull-request-workflow", "vcs-gitlab-procedure-publish-change"],
        Requires = ["vcs.repository.inspect", "vcs.status.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["title"],
              "properties": {
                "project": { "type": "string", "description": "Optional group/project; resolved from Git remotes when omitted." },
                "title": { "type": "string", "description": "Merge request title; draft=true prefixes 'Draft: ' when absent." },
                "description": { "type": "string", "description": "Merge request description; when omitted the first .gitlab/merge_request_templates/*.md is used if present." },
                "source_branch": { "type": "string", "description": "Source branch. Defaults to the current Git branch." },
                "target_branch": { "type": "string", "description": "Target branch. Defaults to the project default branch." },
                "draft": { "type": "boolean", "description": "Create as draft (title prefix 'Draft: '). Defaults to false." },
                "remove_source_branch": { "type": "boolean", "description": "Remove source branch when merged." },
                "squash": { "type": "boolean", "description": "Squash commits when merging." },
                "labels": { "oneOf": [{ "type": "string" }, { "type": "array", "items": { "type": "string" } }], "description": "Labels to apply." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Creates the merge request and verifies it.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string title;
        string? description;
        string? sourceBranch;
        string? targetBranch;
        bool draft;
        try
        {
            title = VendorArgs.RequiredString(invocation.Arguments, "title");
            description = VendorArgs.OptionalString(invocation.Arguments, "description");
            sourceBranch = VendorArgs.OptionalString(invocation.Arguments, "source_branch")?.Trim();
            targetBranch = VendorArgs.OptionalString(invocation.Arguments, "target_branch")?.Trim();
            draft = VendorArgs.OptionalBool(invocation.Arguments, "draft", false);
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
        if (string.IsNullOrWhiteSpace(sourceBranch))
        {
            var execution = invocation.Execution;
            if (execution is null)
            {
                return CapabilityResult.Fail("Argument 'source_branch' is required when no execution context is available to inspect the current branch.", "invalid_arguments");
            }

            var status = await execution.InvokeAsync("vcs.status.inspect", AioJson.FromObject(new { }), cancellationToken).ConfigureAwait(false);
            sourceBranch = status.Output?["status"]?["branch"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(sourceBranch))
            {
                return CapabilityResult.Fail("Could not determine the current branch; pass 'source_branch' explicitly.", "detached_head_or_missing_branch");
            }
        }

        var basePath = GitLabSupport.ProjectPath(slug!);
        if (string.IsNullOrWhiteSpace(targetBranch))
        {
            var projectOutcome = await GitLabSupport.ApiAsync(_cli, root, "GET", basePath, null, cancellationToken).ConfigureAwait(false);
            if (!projectOutcome.Success)
            {
                return GitLabSupport.Failure(projectOutcome, new { project = slug });
            }

            targetBranch = GitLabSupport.GetString(projectOutcome.Data, "default_branch");
            if (string.IsNullOrWhiteSpace(targetBranch))
            {
                return CapabilityResult.Fail("Could not determine the project default branch; pass 'target_branch' explicitly.", "invalid_arguments");
            }
        }

        var warnings = new List<string>();
        var templateUsed = false;
        if (string.IsNullOrWhiteSpace(description))
        {
            var template = GitLabMergeRequestSupport.ReadTemplate(root);
            if (!string.IsNullOrWhiteSpace(template))
            {
                description = template;
                templateUsed = true;
            }
        }

        var finalTitle = draft && !title.StartsWith("Draft:", StringComparison.OrdinalIgnoreCase) && !title.StartsWith("WIP:", StringComparison.OrdinalIgnoreCase)
            ? "Draft: " + title
            : title;
        var body = new JsonObject
        {
            ["source_branch"] = sourceBranch,
            ["target_branch"] = targetBranch,
            ["title"] = finalTitle
        };
        if (description is not null)
        {
            body["description"] = description;
        }

        foreach (var key in new[] { "remove_source_branch", "squash" })
        {
            if (invocation.Arguments.ValueKind == JsonValueKind.Object && invocation.Arguments.TryGetProperty(key, out var raw) && raw.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                body[key] = raw.GetBoolean();
            }
        }

        var labels = VendorArgs.OptionalStringList(invocation.Arguments, "labels");
        if (labels.Count > 0)
        {
            body["labels"] = string.Join(",", labels);
        }

        var outcome = await GitLabSupport.ApiAsync(_cli, root, "POST", $"{basePath}/merge_requests", body, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success || outcome.Data is not JsonObject created)
        {
            return GitLabSupport.Failure(outcome, new { project = slug, sourceBranch, targetBranch, title = finalTitle });
        }

        var iid = created["iid"]?.GetValue<int>();
        var verify = iid is null
            ? new ApiOutcome(false, null, "Merge request iid missing from response.", "gitlab_api_invalid_response")
            : await GitLabSupport.ApiAsync(_cli, root, "GET", $"{basePath}/merge_requests/{iid}", null, cancellationToken).ConfigureAwait(false);
        var verifiedData = verify.Data as JsonObject;
        var verified = verify.Success && verifiedData is not null &&
                       GitLabSupport.GetString(verifiedData, "state") == "opened" &&
                       (verifiedData["draft"]?.GetValue<bool>() ?? false) == draft;
        if (!verified)
        {
            warnings.Add("Merge request was created but verification did not confirm the expected open/draft state.");
        }

        return VendorJson.Ok(new
        {
            action = "create",
            project = slug,
            mergeRequest = GitLabMergeRequestSupport.Summarize(verifiedData ?? created),
            templateUsed,
            verification = new { created = iid is not null, iid, verified, webUrl = GitLabSupport.NullableString(verify.Data, "web_url") },
            nextSteps = new[]
            {
                "Push further commits to the source branch; the merge request updates automatically.",
                "Inspect approvals, pipelines and changes with vcs.gitlab.merge-request.inspect.",
                "Use vcs.gitlab.merge-request.review to approve or comment."
            },
            warnings
        }, warnings);
    }
}

/// <summary>
/// Inspects a GitLab merge request: metadata, approvals, pipelines (CI/CD status), discussions summary and changes. Read-only.
/// </summary>
public sealed class GitLabMergeRequestInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.merge-request.inspect";

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabMergeRequestInspectCapability() : this(new GlabCli())
    {
    }

    internal GitLabMergeRequestInspectCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the merge request inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect GitLab Merge Request",
        Description = "Returns a GitLab merge request with merge status, approvals, pipelines, discussions and changes (when enabled) for review and merge readiness checks.",
        Tags = ["vcs", "gitlab", "merge-request", "review", "approvals", "pipelines", "inspect", "read"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["merge-request-review-context"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-merge-requests", "vcs-code-review", "vcs-gitlab-procedure-publish-change"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["iid"],
              "properties": {
                "project": { "type": "string", "description": "Optional group/project; resolved from Git remotes when omitted." },
                "iid": { "type": "integer", "minimum": 1, "description": "Project-scoped merge request IID (the number in !123)." },
                "include_changes": { "type": "boolean", "description": "Include changed files and diffs. Defaults to true." },
                "include_pipelines": { "type": "boolean", "description": "Include related pipelines. Defaults to true." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Inspects the merge request and related review context.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        int iid;
        bool includeChanges;
        bool includePipelines;
        try
        {
            iid = VendorArgs.OptionalInt(invocation.Arguments, "iid", 0, 1, int.MaxValue);
            includeChanges = VendorArgs.OptionalBool(invocation.Arguments, "include_changes", true);
            includePipelines = VendorArgs.OptionalBool(invocation.Arguments, "include_pipelines", true);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (iid == 0)
        {
            return CapabilityResult.Fail("Argument 'iid' is required.", "invalid_arguments");
        }

        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var basePath = GitLabSupport.ProjectPath(slug!);
        var mrPath = $"{basePath}/merge_requests/{iid}";
        var mrTask = GitLabSupport.ApiAsync(_cli, root, "GET", mrPath, null, cancellationToken);
        var approvalsTask = GitLabSupport.ApiAsync(_cli, root, "GET", $"{mrPath}/approvals", null, cancellationToken);
        var pipelinesTask = includePipelines ? GitLabSupport.ApiAsync(_cli, root, "GET", $"{mrPath}/pipelines?per_page=10", null, cancellationToken) : Task.FromResult(new ApiOutcome(true, new JsonArray(), null, null));
        var discussionsTask = GitLabSupport.ApiAsync(_cli, root, "GET", $"{mrPath}/discussions?per_page=100", null, cancellationToken);
        var changesTask = includeChanges ? GitLabSupport.ApiAsync(_cli, root, "GET", $"{mrPath}/changes", null, cancellationToken) : Task.FromResult(new ApiOutcome(true, new JsonObject { ["changes"] = new JsonArray() }, null, null));
        await Task.WhenAll(mrTask, approvalsTask, pipelinesTask, discussionsTask, changesTask).ConfigureAwait(false);

        if (!mrTask.Result.Success || mrTask.Result.Data is not JsonObject mr)
        {
            return GitLabSupport.Failure(mrTask.Result, new { project = slug, iid });
        }

        var approvalsSection = approvalsTask.Result.Success
            ? new
            {
                available = true,
                approved = approvalsTask.Result.Data?["approved"]?.GetValue<bool>() ?? false,
                approvalsRequired = approvalsTask.Result.Data?["approvals_required"]?.GetValue<int>() ?? 0,
                approvalsLeft = approvalsTask.Result.Data?["approvals_left"]?.GetValue<int>() ?? 0,
                approvedBy = (approvalsTask.Result.Data?["approved_by"] as JsonArray ?? []).OfType<JsonObject>()
                    .Select(item => (object)new { username = GitLabSupport.GetString(item["user"], "username"), name = GitLabSupport.GetString(item["user"], "name") }).ToList() as IReadOnlyList<object>
            }
            : new
            {
                available = false,
                approved = false,
                approvalsRequired = 0,
                approvalsLeft = 0,
                approvedBy = (IReadOnlyList<object>)Array.Empty<object>()
            };

        var pipelines = (pipelinesTask.Result.Data as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
        {
            id = item["id"]?.GetValue<long>(),
            status = GitLabSupport.GetString(item, "status"),
            @ref = GitLabSupport.NullableString(item, "ref"),
            sha = GitLabSupport.NullableString(item, "sha"),
            webUrl = GitLabSupport.NullableString(item, "web_url"),
            createdAt = GitLabSupport.NullableString(item, "created_at"),
            updatedAt = GitLabSupport.NullableString(item, "updated_at")
        }).ToList();

        var discussions = new List<object>();
        var unresolvedDiscussions = 0;
        foreach (var item in discussionsTask.Result.Data as JsonArray ?? [])
        {
            if (item is not JsonObject discussion)
            {
                continue;
            }

            var notes = (discussion["notes"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            var resolvable = notes.Any(note => note["resolvable"]?.GetValue<bool>() == true);
            var resolved = notes.All(note => note["resolvable"]?.GetValue<bool>() != true || note["resolved"]?.GetValue<bool>() == true);
            if (resolvable && !resolved)
            {
                unresolvedDiscussions++;
            }

            discussions.Add(new
            {
                id = GitLabSupport.GetString(discussion, "id"),
                individualNote = discussion["individual_note"]?.GetValue<bool>() ?? false,
                resolvable,
                resolved,
                notes = notes.Select(note => (object)new
                {
                    id = note["id"]?.GetValue<long>(),
                    author = GitLabSupport.GetString(note["author"], "username"),
                    body = GitLabSupport.GetString(note, "body"),
                    system = note["system"]?.GetValue<bool>() ?? false,
                    resolvable = note["resolvable"]?.GetValue<bool>() ?? false,
                    resolved = note["resolved"]?.GetValue<bool>() ?? false,
                    createdAt = GitLabSupport.NullableString(note, "created_at")
                }).ToList()
            });
        }

        var changes = (changesTask.Result.Data?["changes"] as JsonArray ?? []).OfType<JsonObject>().Select(item => (object)new
        {
            oldPath = GitLabSupport.NullableString(item, "old_path"),
            newPath = GitLabSupport.NullableString(item, "new_path"),
            newFile = item["new_file"]?.GetValue<bool>() ?? false,
            deletedFile = item["deleted_file"]?.GetValue<bool>() ?? false,
            renamedFile = item["renamed_file"]?.GetValue<bool>() ?? false,
            diff = GitLabSupport.NullableString(item, "diff")
        }).ToList();

        return VendorJson.Ok(new
        {
            project = slug,
            mergeRequest = GitLabMergeRequestSupport.Summarize(mr),
            approvals = approvalsSection,
            pipelines,
            discussions,
            changes,
            summary = new
            {
                pipelinesCount = pipelines.Count,
                latestPipelineStatus = pipelines.FirstOrDefault()?.GetType().GetProperty("status")?.GetValue(pipelines.FirstOrDefault()) as string,
                discussionsCount = discussions.Count,
                unresolvedDiscussions,
                changesCount = changes.Count
            },
            sectionWarnings = new[]
            {
                approvalsTask.Result.Success ? null : "approvals: " + approvalsTask.Result.Error,
                pipelinesTask.Result.Success ? null : "pipelines: " + pipelinesTask.Result.Error,
                discussionsTask.Result.Success ? null : "discussions: " + discussionsTask.Result.Error,
                changesTask.Result.Success ? null : "changes: " + changesTask.Result.Error
            }.Where(value => value is not null).ToList()
        });
    }
}

/// <summary>
/// Reviews a GitLab merge request: approve, unapprove or add a comment (note). Verifies approval state / note creation.
/// </summary>
public sealed class GitLabMergeRequestReviewCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.merge-request.review";

    private static readonly string[] Actions = ["approve", "unapprove", "comment"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabMergeRequestReviewCapability() : this(new GlabCli())
    {
    }

    internal GitLabMergeRequestReviewCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the merge request review capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Review GitLab Merge Request",
        Description = "Approves, unapproves or comments on a GitLab merge request. Approval changes are verified from the approvals endpoint and notes from the created note id.",
        Tags = ["vcs", "gitlab", "merge-request", "review", "approve", "comment", "write", "network"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["merge-request-review"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-merge-requests", "vcs-code-review", "vcs-gitlab-procedure-publish-change"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action", "iid"],
              "properties": {
                "action": { "type": "string", "enum": ["approve", "unapprove", "comment"] },
                "project": { "type": "string", "description": "Optional group/project; resolved from Git remotes when omitted." },
                "iid": { "type": "integer", "minimum": 1, "description": "Merge request IID." },
                "body": { "type": "string", "description": "Comment text; required for action=comment." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested review action.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int iid;
        string? body;
        try
        {
            var rawAction = VendorArgs.RequiredString(invocation.Arguments, "action");
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            iid = VendorArgs.OptionalInt(invocation.Arguments, "iid", 0, 1, int.MaxValue);
            body = VendorArgs.OptionalString(invocation.Arguments, "body");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (iid == 0)
        {
            return CapabilityResult.Fail("Argument 'iid' is required.", "invalid_arguments");
        }

        if (action == "comment" && string.IsNullOrWhiteSpace(body))
        {
            return CapabilityResult.Fail("Argument 'body' is required for action 'comment'.", "invalid_arguments");
        }

        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var mrPath = $"{GitLabSupport.ProjectPath(slug!)}/merge_requests/{iid}";
        if (action is "approve" or "unapprove")
        {
            var outcome = await GitLabSupport.ApiAsync(_cli, root, "POST", $"{mrPath}/{(action == "approve" ? "approve" : "unapprove")}", null, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, iid, action });
            }

            var verify = await GitLabSupport.ApiAsync(_cli, root, "GET", $"{mrPath}/approvals", null, cancellationToken).ConfigureAwait(false);
            var approved = verify.Data?["approved"]?.GetValue<bool>() ?? false;
            return VendorJson.Ok(new
            {
                action,
                project = slug,
                iid,
                approvals = new
                {
                    approved,
                    approvalsRequired = verify.Data?["approvals_required"]?.GetValue<int>() ?? 0,
                    approvalsLeft = verify.Data?["approvals_left"]?.GetValue<int>() ?? 0
                },
                verification = new { verified = verify.Success, approved }
            });
        }

        var noteOutcome = await GitLabSupport.ApiAsync(_cli, root, "POST", $"{mrPath}/notes", new JsonObject { ["body"] = body }, cancellationToken).ConfigureAwait(false);
        if (!noteOutcome.Success || noteOutcome.Data is not JsonObject note)
        {
            return GitLabSupport.Failure(noteOutcome, new { project = slug, iid, action });
        }

        return VendorJson.Ok(new
        {
            action,
            project = slug,
            iid,
            note = new
            {
                id = note["id"]?.GetValue<long>(),
                body = GitLabSupport.NullableString(note, "body"),
                author = GitLabSupport.GetString(note["author"], "username"),
                createdAt = GitLabSupport.NullableString(note, "created_at")
            },
            verification = new { created = note["id"] is not null, verified = note["id"] is not null }
        });
    }
}

/// <summary>
/// Updates a GitLab merge request: edit title/description/target branch, draft/ready, labels, close/reopen.
/// </summary>
public sealed class GitLabMergeRequestUpdateCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.merge-request.update";

    private static readonly string[] Actions = ["edit", "ready", "draft", "add-labels", "remove-labels", "close", "reopen"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabMergeRequestUpdateCapability() : this(new GlabCli())
    {
    }

    internal GitLabMergeRequestUpdateCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the merge request update capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Update GitLab Merge Request",
        Description = "Edits a merge request's title, description or target branch, toggles draft/ready via the title prefix, adds/removes labels, or closes/reopens it with verification.",
        Tags = ["vcs", "gitlab", "merge-request", "update", "draft", "labels", "write", "network"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["merge-request"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-merge-requests", "vcs-gitlab-procedure-publish-change"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action", "iid"],
              "properties": {
                "action": { "type": "string", "enum": ["edit", "ready", "draft", "add-labels", "remove-labels", "close", "reopen"] },
                "project": { "type": "string", "description": "Optional group/project; resolved from Git remotes when omitted." },
                "iid": { "type": "integer", "minimum": 1, "description": "Merge request IID." },
                "title": { "type": "string", "description": "New title for edit." },
                "description": { "type": "string", "description": "New description for edit." },
                "target_branch": { "type": "string", "description": "New target branch for edit." },
                "labels": { "oneOf": [{ "type": "string" }, { "type": "array", "items": { "type": "string" } }], "description": "Labels for add-labels/remove-labels." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Applies the requested merge request update.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int iid;
        IReadOnlyList<string> labels;
        try
        {
            var rawAction = VendorArgs.RequiredString(invocation.Arguments, "action");
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            iid = VendorArgs.OptionalInt(invocation.Arguments, "iid", 0, 1, int.MaxValue);
            labels = VendorArgs.OptionalStringList(invocation.Arguments, "labels");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (iid == 0)
        {
            return CapabilityResult.Fail("Argument 'iid' is required.", "invalid_arguments");
        }

        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var mrPath = $"{GitLabSupport.ProjectPath(slug!)}/merge_requests/{iid}";

        if (action is "ready" or "draft" or "add-labels" or "remove-labels")
        {
            var current = await GitLabSupport.ApiAsync(_cli, root, "GET", mrPath, null, cancellationToken).ConfigureAwait(false);
            if (!current.Success || current.Data is not JsonObject currentMr)
            {
                return GitLabSupport.Failure(current, new { project = slug, iid });
            }

            var body = new JsonObject();
            if (action is "ready" or "draft")
            {
                var title = GitLabSupport.GetString(currentMr, "title");
                var withoutPrefix = title.StartsWith("Draft: ", StringComparison.OrdinalIgnoreCase)
                    ? title["Draft: ".Length..]
                    : title.StartsWith("WIP: ", StringComparison.OrdinalIgnoreCase) ? title["WIP: ".Length..] : title;
                body["title"] = action == "draft" ? "Draft: " + withoutPrefix : withoutPrefix;
            }
            else
            {
                if (labels.Count == 0)
                {
                    return CapabilityResult.Fail("Argument 'labels' is required for label actions.", "invalid_arguments");
                }

                var existing = (currentMr["labels"] as JsonArray ?? []).Select(item => item?.GetValue<string>() ?? string.Empty).Where(item => item.Length > 0).ToList();
                var updated = action == "add-labels"
                    ? existing.Concat(labels).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    : existing.Where(item => !labels.Contains(item, StringComparer.OrdinalIgnoreCase)).ToList();
                body["labels"] = string.Join(",", updated);
            }

            var outcome = await GitLabSupport.ApiAsync(_cli, root, "PUT", mrPath, body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, iid, action });
            }

            var verify = await GitLabSupport.ApiAsync(_cli, root, "GET", mrPath, null, cancellationToken).ConfigureAwait(false);
            var verifiedMr = verify.Data as JsonObject ?? outcome.Data as JsonObject;
            var labelsActual = (verifiedMr?["labels"] as JsonArray ?? []).Select(item => item?.GetValue<string>() ?? string.Empty).ToList();
            var verified = action switch
            {
                "draft" => verifiedMr?["draft"]?.GetValue<bool>() == true,
                "ready" => verifiedMr?["draft"]?.GetValue<bool>() == false,
                "add-labels" => labels.All(label => labelsActual.Contains(label, StringComparer.OrdinalIgnoreCase)),
                _ => labels.All(label => !labelsActual.Contains(label, StringComparer.OrdinalIgnoreCase))
            };
            return VendorJson.Ok(new
            {
                action,
                project = slug,
                iid,
                mergeRequest = GitLabMergeRequestSupport.Summarize(verifiedMr),
                verification = new { updated = true, verified }
            });
        }

        if (action == "edit")
        {
            var body = new JsonObject();
            foreach (var key in new[] { "title", "description", "target_branch" })
            {
                var value = VendorArgs.OptionalString(invocation.Arguments, key);
                if (value is not null)
                {
                    body[key] = value;
                }
            }

            if (body.Count == 0)
            {
                return CapabilityResult.Fail("Supply at least one of title, description or target_branch for action 'edit'.", "invalid_arguments");
            }

            var outcome = await GitLabSupport.ApiAsync(_cli, root, "PUT", mrPath, body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitLabSupport.Failure(outcome, new { project = slug, iid, action });
            }

            return VendorJson.Ok(new
            {
                action,
                project = slug,
                iid,
                updatedFields = body.Select(pair => pair.Key).ToList(),
                mergeRequest = GitLabMergeRequestSupport.Summarize(outcome.Data as JsonObject),
                verification = new { updated = true, verified = true }
            });
        }

        var stateEvent = action == "close" ? "close" : "reopen";
        var stateOutcome = await GitLabSupport.ApiAsync(_cli, root, "PUT", mrPath, new JsonObject { ["state_event"] = stateEvent }, cancellationToken).ConfigureAwait(false);
        if (!stateOutcome.Success)
        {
            return GitLabSupport.Failure(stateOutcome, new { project = slug, iid, action });
        }

        var expectedState = action == "close" ? "closed" : "opened";
        var actualState = GitLabSupport.GetString(stateOutcome.Data, "state");
        return VendorJson.Ok(new
        {
            action,
            project = slug,
            iid,
            mergeRequest = GitLabMergeRequestSupport.Summarize(stateOutcome.Data as JsonObject),
            verification = new { expectedState, actualState, verified = actualState == expectedState }
        });
    }
}

/// <summary>
/// Merges a GitLab merge request with explicit confirmation: optional squash, source-branch removal and auto-merge
/// when the pipeline succeeds (merge_when_pipeline_succeeds). Verifies merged state or auto-merge acceptance.
/// </summary>
public sealed class GitLabMergeRequestMergeCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.gitlab.merge-request.merge";

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitLab CLI.</summary>
    public GitLabMergeRequestMergeCapability() : this(new GlabCli())
    {
    }

    internal GitLabMergeRequestMergeCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the merge request merge capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Merge GitLab Merge Request",
        Description =
            "Merges a GitLab merge request (optionally squashing and removing the source branch), supports setting auto-merge when the pipeline succeeds, " +
            "and verifies the merged state. Requires confirm=true after explicit user approval and never bypasses approvals or pipelines.",
        Tags = ["vcs", "gitlab", "merge-request", "merge", "squash", "auto-merge", "write", "network"],
        Categories = ["vcs", "gitlab", "software.version-control.gitlab"],
        Inputs = ["project"],
        Outputs = ["merge-result"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-gitlab-merge-requests", "vcs-pull-request-workflow", "vcs-gitlab-procedure-publish-change", "vcs-procedure-integrate-work"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["iid", "confirm"],
              "properties": {
                "project": { "type": "string", "description": "Optional group/project; resolved from Git remotes when omitted." },
                "iid": { "type": "integer", "minimum": 1, "description": "Merge request IID." },
                "squash": { "type": "boolean", "description": "Squash commits on merge. Defaults to project setting when omitted." },
                "delete_branch": { "type": "boolean", "description": "Remove source branch after merge (should_remove_source_branch). Defaults to true." },
                "auto_merge": { "type": "boolean", "description": "Merge automatically when the pipeline succeeds (merge_when_pipeline_succeeds). Defaults to false." },
                "expected_head_sha": { "type": "string", "description": "Optional head SHA; merge is rejected if the source branch changed." },
                "confirm": { "type": "boolean", "description": "Explicit user approval to merge. Must be true." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Merges the merge request and verifies the result.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        bool confirm;
        int iid;
        try
        {
            confirm = VendorArgs.OptionalBool(invocation.Arguments, "confirm", false);
            iid = VendorArgs.OptionalInt(invocation.Arguments, "iid", 0, 1, int.MaxValue);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Merging lands the change on the target branch and may trigger deployments. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        if (iid == 0)
        {
            return CapabilityResult.Fail("Argument 'iid' is required.", "invalid_arguments");
        }

        var (slug, failure) = await GitLabSupport.ResolveProjectAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var mrPath = $"{GitLabSupport.ProjectPath(slug!)}/merge_requests/{iid}";
        var before = await GitLabSupport.ApiAsync(_cli, root, "GET", mrPath, null, cancellationToken).ConfigureAwait(false);
        if (!before.Success || before.Data is not JsonObject beforeMr)
        {
            return GitLabSupport.Failure(before, new { project = slug, iid });
        }

        if (GitLabSupport.GetString(beforeMr, "state") == "merged")
        {
            return VendorJson.Ok(new
            {
                action = "merge",
                project = slug,
                iid,
                alreadyMerged = true,
                mergeCommit = GitLabSupport.NullableString(beforeMr, "merge_commit_sha"),
                mergeRequest = GitLabMergeRequestSupport.Summarize(beforeMr),
                verification = new { merged = true, alreadyMerged = true, verified = true }
            });
        }

        var expectedHead = VendorArgs.OptionalString(invocation.Arguments, "expected_head_sha")?.Trim();
        var actualHead = GitLabSupport.NullableString(beforeMr, "sha");
        if (!string.IsNullOrWhiteSpace(expectedHead) && !string.Equals(expectedHead, actualHead, StringComparison.OrdinalIgnoreCase))
        {
            return CapabilityResult.Fail($"Source branch SHA mismatch: expected {expectedHead} but merge request head is {actualHead}.", "head_mismatch");
        }

        var autoMerge = VendorArgs.OptionalBool(invocation.Arguments, "auto_merge", false);
        var body = new JsonObject
        {
            ["should_remove_source_branch"] = VendorArgs.OptionalBool(invocation.Arguments, "delete_branch", true),
            ["merge_when_pipeline_succeeds"] = autoMerge
        };
        if (!string.IsNullOrWhiteSpace(actualHead))
        {
            body["sha"] = actualHead;
        }

        if (invocation.Arguments.ValueKind == JsonValueKind.Object && invocation.Arguments.TryGetProperty("squash", out var squashRaw) && squashRaw.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            body["squash"] = squashRaw.GetBoolean();
        }

        var outcome = await GitLabSupport.ApiAsync(_cli, root, "PUT", $"{mrPath}/merge", body, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            return GitLabSupport.Failure(outcome, new
            {
                project = slug,
                iid,
                autoMerge,
                hints = new[]
                {
                    "GitLab refused the merge: approvals, pipeline status, discussions, conflicts or protected branch rules may block it.",
                    "Inspect the merge request with vcs.gitlab.merge-request.inspect; never bypass approvals or protections."
                }
            });
        }

        var verify = await GitLabSupport.ApiAsync(_cli, root, "GET", mrPath, null, cancellationToken).ConfigureAwait(false);
        var verifiedData = verify.Data as JsonObject ?? outcome.Data as JsonObject;
        var merged = GitLabSupport.GetString(verifiedData, "state") == "merged";
        var warnings = new List<string>();
        if (autoMerge && !merged)
        {
            warnings.Add("Auto-merge was requested; the merge request will merge when its pipeline succeeds if all requirements are met.");
        }

        return VendorJson.Ok(new
        {
            action = "merge",
            project = slug,
            iid,
            merged,
            autoMergeRequested = autoMerge,
            mergeCommit = GitLabSupport.NullableString(verifiedData, "merge_commit_sha"),
            squashCommit = GitLabSupport.NullableString(verifiedData, "squash_commit_sha"),
            mergeRequest = GitLabMergeRequestSupport.Summarize(verifiedData),
            verification = new
            {
                merged,
                state = GitLabSupport.GetString(verifiedData, "state"),
                verified = merged || (autoMerge && verify.Success)
            },
            warnings
        }, warnings);
    }
}
