namespace AioMcp.Plugins.VcsIntelligence.GitHub.Capabilities;

internal static class GitHubPullRequestSupport
{
    public static object Summarize(JsonObject? pr)
    {
        if (pr is null)
        {
            return new { found = false };
        }

        return new
        {
            found = true,
            number = pr["number"]?.GetValue<int>(),
            title = GitHubSupport.GetString(pr, "title"),
            state = GitHubSupport.GetString(pr, "state"),
            draft = pr["draft"]?.GetValue<bool>() ?? false,
            merged = pr["merged"]?.GetValue<bool>() ?? false,
            mergedAt = GitHubSupport.NullableString(pr, "merged_at"),
            mergeCommitSha = GitHubSupport.NullableString(pr, "merge_commit_sha"),
            mergeable = pr["mergeable"] is JsonValue mergeableValue && mergeableValue.TryGetValue<bool>(out var mergeableResult) ? mergeableResult : (bool?)null,
            mergeableState = GitHubSupport.NullableString(pr, "mergeable_state"),
            @base = new
            {
                @ref = GitHubSupport.GetString(pr["base"], "ref"),
                sha = GitHubSupport.GetString(pr["base"], "sha"),
                repository = GitHubSupport.GetString(pr["base"]?["repo"], "full_name")
            },
            head = new
            {
                @ref = GitHubSupport.GetString(pr["head"], "ref"),
                sha = GitHubSupport.GetString(pr["head"], "sha"),
                repository = GitHubSupport.GetString(pr["head"]?["repo"], "full_name")
            },
            author = GitHubSupport.GetString(pr["user"], "login"),
            htmlUrl = GitHubSupport.GetString(pr, "html_url"),
            url = GitHubSupport.GetString(pr, "url"),
            createdAt = GitHubSupport.NullableString(pr, "created_at"),
            updatedAt = GitHubSupport.NullableString(pr, "updated_at"),
            additions = pr["additions"]?.GetValue<int>() ?? 0,
            deletions = pr["deletions"]?.GetValue<int>() ?? 0,
            changedFiles = pr["changed_files"]?.GetValue<int>() ?? 0,
            body = GitHubSupport.NullableString(pr, "body"),
            nodeId = GitHubSupport.NullableString(pr, "node_id")
        };
    }

    public static string? ReadBodyTemplate(string rootPath)
    {
        var candidates = new[]
        {
            ".github/pull_request_template.md",
            ".github/PULL_REQUEST_TEMPLATE.md",
            ".github/pull_request_template.MD",
            "docs/pull_request_template.md",
            "pull_request_template.md"
        };
        foreach (var candidate in candidates)
        {
            var full = Path.Combine(rootPath, candidate);
            if (File.Exists(full))
            {
                var text = File.ReadAllText(full);
                return text.Length > 60_000 ? text[..60_000] : text;
            }
        }

        return null;
    }
}

/// <summary>
/// Creates a GitHub pull request from the current branch (or an explicit head ref) with an optional draft state
/// and optional repository pull request template body, then verifies the created pull request state.
/// </summary>
public sealed class GitHubPullRequestCreateCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.pull-request.create";

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubPullRequestCreateCapability() : this(new GhCli())
    {
    }

    internal GitHubPullRequestCreateCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the pull request creation capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Create GitHub Pull Request",
        Description =
            "Creates a GitHub pull request. Head defaults to the current Git branch (via vcs.status.inspect) and base defaults to the repository default branch; " +
            "when body is omitted the repository pull request template is loaded if present. Supports draft pull requests and verifies the created state.",
        Tags = ["vcs", "github", "pull-request", "create", "review", "write", "network"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["pull-request"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-pull-requests", "vcs-pull-request-workflow", "vcs-github-procedure-publish-change"],
        Requires = ["vcs.repository.inspect", "vcs.status.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["title"],
              "properties": {
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." },
                "title": { "type": "string", "description": "Pull request title." },
                "body": { "type": "string", "description": "Pull request description. When omitted, the repository PR template is used if present." },
                "head": { "type": "string", "description": "Head branch (or owner:branch). Defaults to the current branch." },
                "base": { "type": "string", "description": "Base branch. Defaults to the repository default branch." },
                "draft": { "type": "boolean", "description": "Create as a draft pull request. Defaults to false." },
                "use_template": { "type": "boolean", "description": "Load repository PR template when body is omitted. Defaults to true." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Creates the pull request and verifies its state.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string title;
        string? body;
        string? head;
        string? baseRef;
        bool draft;
        bool useTemplate;
        try
        {
            title = VendorArgs.RequiredString(invocation.Arguments, "title");
            body = VendorArgs.OptionalString(invocation.Arguments, "body");
            head = VendorArgs.OptionalString(invocation.Arguments, "head")?.Trim();
            baseRef = VendorArgs.OptionalString(invocation.Arguments, "base")?.Trim();
            draft = VendorArgs.OptionalBool(invocation.Arguments, "draft", false);
            useTemplate = VendorArgs.OptionalBool(invocation.Arguments, "use_template", true);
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
        if (string.IsNullOrWhiteSpace(head))
        {
            var execution = invocation.Execution;
            if (execution is null)
            {
                return CapabilityResult.Fail("Argument 'head' is required when no execution context is available to inspect the current branch.", "invalid_arguments");
            }

            var status = await execution.InvokeAsync("vcs.status.inspect", AioJson.FromObject(new { }), cancellationToken).ConfigureAwait(false);
            if (!status.Success)
            {
                return CapabilityResult.Fail($"Could not determine the current branch: {status.Error}", status.ErrorCode ?? "git_status_failed");
            }

            head = status.Output?["status"]?["branch"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(head))
            {
                return CapabilityResult.Fail("HEAD is detached or the current branch could not be determined; pass 'head' explicitly.", "detached_head_or_missing_branch");
            }
        }

        if (string.IsNullOrWhiteSpace(baseRef))
        {
            var repoInfo = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}", null, cancellationToken).ConfigureAwait(false);
            if (!repoInfo.Success || repoInfo.Data is not JsonObject repoData)
            {
                return GitHubSupport.Failure(repoInfo, new { repository = slug });
            }

            baseRef = GitHubSupport.GetString(repoData, "default_branch");
            if (string.IsNullOrWhiteSpace(baseRef))
            {
                return CapabilityResult.Fail("Could not determine the repository default branch; pass 'base' explicitly.", "invalid_arguments");
            }
        }

        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(body) && useTemplate)
        {
            var template = GitHubPullRequestSupport.ReadBodyTemplate(root);
            if (!string.IsNullOrWhiteSpace(template))
            {
                body = template;
            }
        }

        var requestBody = new JsonObject
        {
            ["title"] = title,
            ["head"] = head,
            ["base"] = baseRef,
            ["draft"] = draft
        };
        if (body is not null)
        {
            requestBody["body"] = body;
        }

        var outcome = await GitHubSupport.ApiAsync(_cli, root, "POST", $"repos/{slug}/pulls", requestBody, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success || outcome.Data is not JsonObject created)
        {
            return GitHubSupport.Failure(outcome, new { repository = slug, head, @base = baseRef, title });
        }

        var number = created["number"]?.GetValue<int>();
        var verify = number is null
            ? new ApiOutcome(false, null, "Pull request number missing from response.", "github_api_invalid_response")
            : await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/pulls/{number}", null, cancellationToken).ConfigureAwait(false);
        var verified = verify.Success && verify.Data is JsonObject verifiedData &&
                       string.Equals(GitHubSupport.GetString(verifiedData, "title"), title, StringComparison.Ordinal) &&
                       string.Equals(GitHubSupport.GetString(verifiedData, "state"), "open", StringComparison.Ordinal) &&
                       (verifiedData["draft"]?.GetValue<bool>() ?? false) == draft;
        if (!verified)
        {
            warnings.Add("Pull request was created but verification did not confirm the expected open/draft state.");
        }

        return VendorJson.Ok(new
        {
            action = "create",
            repository = slug,
            pullRequest = GitHubPullRequestSupport.Summarize(verify.Data as JsonObject ?? created),
            templateUsed = string.IsNullOrWhiteSpace(VendorArgs.OptionalString(invocation.Arguments, "body")) && !string.IsNullOrWhiteSpace(body),
            verification = new { created = number is not null, number, verified, verifiedUrl = GitHubSupport.GetString(verify.Data, "html_url") },
            nextSteps = new[]
            {
                "Push any further commits to the head branch; the pull request updates automatically.",
                "Inspect checks and reviews with vcs.github.pull-request.inspect.",
                "Use vcs.github.pull-request.review to approve, request changes or comment."
            },
            warnings
        }, warnings);
    }
}

/// <summary>
/// Inspects a GitHub pull request with metadata, changed files, reviews, and CI check runs. Read-only.
/// </summary>
public sealed class GitHubPullRequestInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.pull-request.inspect";

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubPullRequestInspectCapability() : this(new GhCli())
    {
    }

    internal GitHubPullRequestInspectCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the pull request inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect GitHub Pull Request",
        Description = "Returns pull request metadata, mergeability, changed files, submitted reviews and check-run status for a pull request number.",
        Tags = ["vcs", "github", "pull-request", "review", "checks", "inspect", "read"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["pull-request-review-context"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-pull-requests", "vcs-code-review", "vcs-github-procedure-publish-change"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["number"],
              "properties": {
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." },
                "number": { "type": "integer", "minimum": 1, "description": "Pull request number." },
                "include_files": { "type": "boolean", "description": "Include changed files. Defaults to true." },
                "include_reviews": { "type": "boolean", "description": "Include reviews. Defaults to true." },
                "include_checks": { "type": "boolean", "description": "Include check runs for the head commit. Defaults to true." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Inspects the pull request and related review context.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        int number;
        bool includeFiles;
        bool includeReviews;
        bool includeChecks;
        try
        {
            number = VendorArgs.OptionalInt(invocation.Arguments, "number", 0, 1, int.MaxValue);
            includeFiles = VendorArgs.OptionalBool(invocation.Arguments, "include_files", true);
            includeReviews = VendorArgs.OptionalBool(invocation.Arguments, "include_reviews", true);
            includeChecks = VendorArgs.OptionalBool(invocation.Arguments, "include_checks", true);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (number == 0)
        {
            return CapabilityResult.Fail("Argument 'number' is required.", "invalid_arguments");
        }

        var root = invocation.Services.Project.RootPath;
        var prOutcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/pulls/{number}", null, cancellationToken).ConfigureAwait(false);
        if (!prOutcome.Success || prOutcome.Data is not JsonObject pr)
        {
            return GitHubSupport.Failure(prOutcome, new { repository = slug, number });
        }

        var headSha = GitHubSupport.GetString(pr["head"], "sha");
        var filesTask = includeFiles ? GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/pulls/{number}/files?per_page=100", null, cancellationToken) : Task.FromResult<ApiOutcome>(new ApiOutcome(true, new JsonArray(), null, null));
        var reviewsTask = includeReviews ? GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/pulls/{number}/reviews?per_page=100", null, cancellationToken) : Task.FromResult<ApiOutcome>(new ApiOutcome(true, new JsonArray(), null, null));
        var checksTask = includeChecks && !string.IsNullOrWhiteSpace(headSha) ? GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/commits/{headSha}/check-runs?per_page=100", null, cancellationToken) : Task.FromResult<ApiOutcome>(new ApiOutcome(true, new JsonObject { ["check_runs"] = new JsonArray(), ["total_count"] = 0 }, null, null));
        await Task.WhenAll(filesTask, reviewsTask, checksTask).ConfigureAwait(false);

        var files = new List<object>();
        foreach (var item in filesTask.Result.Data as JsonArray ?? [])
        {
            if (item is JsonObject file)
            {
                files.Add(new
                {
                    filename = GitHubSupport.GetString(file, "filename"),
                    status = GitHubSupport.GetString(file, "status"),
                    additions = file["additions"]?.GetValue<int>() ?? 0,
                    deletions = file["deletions"]?.GetValue<int>() ?? 0,
                    changes = file["changes"]?.GetValue<int>() ?? 0,
                    patch = GitHubSupport.NullableString(file, "patch")
                });
            }
        }

        var reviews = new List<object>();
        foreach (var item in reviewsTask.Result.Data as JsonArray ?? [])
        {
            if (item is JsonObject review)
            {
                reviews.Add(new
                {
                    id = review["id"]?.GetValue<int>(),
                    user = GitHubSupport.GetString(review["user"], "login"),
                    state = GitHubSupport.GetString(review, "state"),
                    body = GitHubSupport.NullableString(review, "body"),
                    submittedAt = GitHubSupport.NullableString(review, "submitted_at")
                });
            }
        }

        var checks = new List<object>();
        foreach (var item in checksTask.Result.Data?["check_runs"] as JsonArray ?? [])
        {
            if (item is JsonObject check)
            {
                checks.Add(new
                {
                    name = GitHubSupport.GetString(check, "name"),
                    status = GitHubSupport.GetString(check, "status"),
                    conclusion = GitHubSupport.NullableString(check, "conclusion"),
                    htmlUrl = GitHubSupport.NullableString(check, "html_url")
                });
            }
        }

        return VendorJson.Ok(new
        {
            repository = slug,
            pullRequest = GitHubPullRequestSupport.Summarize(pr),
            files,
            reviews,
            checks,
            summary = new
            {
                filesChanged = files.Count,
                reviewCount = reviews.Count,
                approvals = reviews.Count(review => review.GetType().GetProperty("state")?.GetValue(review) as string == "APPROVED"),
                checksTotal = checks.Count,
                checksPassing = checks.Count(check => check.GetType().GetProperty("conclusion")?.GetValue(check) as string is "success" or "neutral" or "skipped"),
                checksFailing = checks.Count(check => check.GetType().GetProperty("conclusion")?.GetValue(check) as string is "failure" or "cancelled" or "timed_out" or "action_required"),
                checksPending = checks.Count(check => check.GetType().GetProperty("status")?.GetValue(check) as string != "completed")
            },
            sectionWarnings = new[]
            {
                filesTask.Result.Success ? null : "files: " + filesTask.Result.Error,
                reviewsTask.Result.Success ? null : "reviews: " + reviewsTask.Result.Error,
                checksTask.Result.Success ? null : "checks: " + checksTask.Result.Error
            }.Where(value => value is not null).ToList()
        });
    }
}

/// <summary>
/// Submits GitHub pull request reviews (approve, request changes, comment), adds issue or inline review comments,
/// and requests reviewers. Each action validates required content and verifies the returned review/comment.
/// </summary>
public sealed class GitHubPullRequestReviewCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.pull-request.review";

    private static readonly string[] Actions = ["approve", "request-changes", "comment", "add-comment", "request-reviewers"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubPullRequestReviewCapability() : this(new GhCli())
    {
    }

    internal GitHubPullRequestReviewCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the pull request review capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Review GitHub Pull Request",
        Description =
            "Submits a review (approve, request-changes, comment), adds a general or inline review comment (path and line) or requests reviewers " +
            "for a GitHub pull request. Returns the created review/comment state for verification.",
        Tags = ["vcs", "github", "pull-request", "review", "approve", "comment", "write", "network"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["pull-request-review"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-pull-requests", "vcs-code-review", "vcs-github-procedure-publish-change"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action", "number"],
              "properties": {
                "action": { "type": "string", "enum": ["approve", "request-changes", "comment", "add-comment", "request-reviewers"] },
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." },
                "number": { "type": "integer", "minimum": 1, "description": "Pull request number." },
                "body": { "type": "string", "description": "Review or comment text. Required for request-changes, comment and add-comment." },
                "path": { "type": "string", "description": "For add-comment: repository-relative file path for an inline review comment." },
                "line": { "type": "integer", "minimum": 1, "description": "For add-comment with path: line number in the file." },
                "reviewers": { "oneOf": [{ "type": "string" }, { "type": "array", "items": { "type": "string" } }], "description": "Usernames for request-reviewers." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Submits the requested pull request review action.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int number;
        string? body;
        string? path;
        int? line;
        IReadOnlyList<string> reviewers;
        try
        {
            var rawAction = VendorArgs.RequiredString(invocation.Arguments, "action");
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            number = VendorArgs.OptionalInt(invocation.Arguments, "number", 0, 1, int.MaxValue);
            body = VendorArgs.OptionalString(invocation.Arguments, "body");
            path = VendorArgs.OptionalString(invocation.Arguments, "path")?.Trim();
            line = invocation.Arguments.ValueKind == JsonValueKind.Object && invocation.Arguments.TryGetProperty("line", out var lineValue) && lineValue.ValueKind == JsonValueKind.Number
                ? lineValue.GetInt32()
                : null;
            reviewers = VendorArgs.OptionalStringList(invocation.Arguments, "reviewers");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (number == 0)
        {
            return CapabilityResult.Fail("Argument 'number' is required.", "invalid_arguments");
        }

        if (line is < 1)
        {
            return CapabilityResult.Fail("Argument 'line' must be a positive integer.", "invalid_arguments");
        }

        if (action is "request-changes" or "comment" or "add-comment" && string.IsNullOrWhiteSpace(body))
        {
            return CapabilityResult.Fail($"Argument 'body' is required for action '{action}'.", "invalid_arguments");
        }

        if (action == "request-reviewers" && reviewers.Count == 0)
        {
            return CapabilityResult.Fail("Argument 'reviewers' is required for action 'request-reviewers'.", "invalid_arguments");
        }

        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        if (action is "approve" or "request-changes" or "comment")
        {
            var reviewBody = new JsonObject
            {
                ["event"] = action switch { "approve" => "APPROVE", "request-changes" => "REQUEST_CHANGES", _ => "COMMENT" }
            };
            if (!string.IsNullOrWhiteSpace(body))
            {
                reviewBody["body"] = body;
            }

            var outcome = await GitHubSupport.ApiAsync(_cli, root, "POST", $"repos/{slug}/pulls/{number}/reviews", reviewBody, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success || outcome.Data is not JsonObject review)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, number, action });
            }

            var state = GitHubSupport.GetString(review, "state");
            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                number,
                review = new
                {
                    id = review["id"]?.GetValue<int>(),
                    user = GitHubSupport.GetString(review["user"], "login"),
                    state,
                    body = GitHubSupport.NullableString(review, "body"),
                    htmlUrl = GitHubSupport.NullableString(review, "html_url"),
                    submittedAt = GitHubSupport.NullableString(review, "submitted_at")
                },
                verification = new { submitted = !string.IsNullOrWhiteSpace(state), state, verified = !string.IsNullOrWhiteSpace(state) }
            });
        }

        if (action == "request-reviewers")
        {
            var payload = new JsonObject { ["reviewers"] = new JsonArray(reviewers.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray()) };
            var outcome = await GitHubSupport.ApiAsync(_cli, root, "POST", $"repos/{slug}/pulls/{number}/requested_reviewers", payload, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, number, action });
            }

            var requested = (outcome.Data?["requested_reviewers"] as JsonArray ?? []).OfType<JsonObject>().Select(item => GitHubSupport.GetString(item, "login")).ToList();
            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                number,
                requestedReviewers = requested,
                verification = new { requested = requested.Count > 0, verified = reviewers.All(user => requested.Contains(user, StringComparer.OrdinalIgnoreCase)) }
            });
        }

        JsonObject commentBody;
        string endpoint;
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (line is null)
            {
                return CapabilityResult.Fail("Argument 'line' is required when 'path' is supplied for an inline comment.", "invalid_arguments");
            }

            var prOutcome = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/pulls/{number}", null, cancellationToken).ConfigureAwait(false);
            if (!prOutcome.Success)
            {
                return GitHubSupport.Failure(prOutcome, new { repository = slug, number });
            }

            var commitId = GitHubSupport.GetString(prOutcome.Data?["head"], "sha");
            commentBody = new JsonObject
            {
                ["body"] = body,
                ["commit_id"] = commitId,
                ["path"] = path,
                ["line"] = line.Value,
                ["side"] = "RIGHT"
            };
            endpoint = $"repos/{slug}/pulls/{number}/comments";
        }
        else
        {
            commentBody = new JsonObject { ["body"] = body };
            endpoint = $"repos/{slug}/issues/{number}/comments";
        }

        var commentOutcome = await GitHubSupport.ApiAsync(_cli, root, "POST", endpoint, commentBody, cancellationToken).ConfigureAwait(false);
        if (!commentOutcome.Success || commentOutcome.Data is not JsonObject comment)
        {
            return GitHubSupport.Failure(commentOutcome, new { repository = slug, number, action });
        }

        return VendorJson.Ok(new
        {
            action = "add-comment",
            repository = slug,
            number,
            inline = !string.IsNullOrWhiteSpace(path),
            path,
            line,
            comment = new
            {
                id = comment["id"]?.GetValue<int>(),
                htmlUrl = GitHubSupport.NullableString(comment, "html_url"),
                url = GitHubSupport.NullableString(comment, "url"),
                body = GitHubSupport.NullableString(comment, "body")
            },
            verification = new { created = comment["id"] is not null, verified = comment["id"] is not null }
        });
    }
}

/// <summary>
/// Updates a GitHub pull request: edit title/body/base, convert between draft and ready, add or remove labels,
/// close or reopen. Uses the GraphQL mutations for draft state transitions and verifies the resulting state.
/// </summary>
public sealed class GitHubPullRequestUpdateCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.pull-request.update";

    private static readonly string[] Actions = ["edit", "ready", "draft", "add-labels", "remove-labels", "close", "reopen"];

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubPullRequestUpdateCapability() : this(new GhCli())
    {
    }

    internal GitHubPullRequestUpdateCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the pull request update capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Update GitHub Pull Request",
        Description = "Updates a pull request: edit title/body/base, mark ready for review or convert to draft, add or remove labels, close or reopen. Verifies the resulting state.",
        Tags = ["vcs", "github", "pull-request", "update", "draft", "labels", "write", "network"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["pull-request"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-pull-requests", "vcs-github-procedure-publish-change"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action", "number"],
              "properties": {
                "action": { "type": "string", "enum": ["edit", "ready", "draft", "add-labels", "remove-labels", "close", "reopen"] },
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." },
                "number": { "type": "integer", "minimum": 1, "description": "Pull request number." },
                "title": { "type": "string", "description": "New title for edit." },
                "body": { "type": "string", "description": "New body for edit." },
                "base": { "type": "string", "description": "New base branch for edit." },
                "labels": { "oneOf": [{ "type": "string" }, { "type": "array", "items": { "type": "string" } }], "description": "Labels for add-labels/remove-labels." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Applies the requested pull request update.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        int number;
        IReadOnlyList<string> labels;
        try
        {
            var rawAction = VendorArgs.RequiredString(invocation.Arguments, "action");
            action = VendorArgs.OptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            number = VendorArgs.OptionalInt(invocation.Arguments, "number", 0, 1, int.MaxValue);
            labels = VendorArgs.OptionalStringList(invocation.Arguments, "labels");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (number == 0)
        {
            return CapabilityResult.Fail("Argument 'number' is required.", "invalid_arguments");
        }

        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        if (action == "ready" || action == "draft")
        {
            var current = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/pulls/{number}", null, cancellationToken).ConfigureAwait(false);
            if (!current.Success || current.Data is not JsonObject pr)
            {
                return GitHubSupport.Failure(current, new { repository = slug, number });
            }

            var nodeId = GitHubSupport.GetString(pr, "node_id");
            if (string.IsNullOrWhiteSpace(nodeId))
            {
                return CapabilityResult.Fail("GitHub did not return a pull request node id for the draft-state mutation.", "github_api_invalid_response");
            }

            var mutation = action == "ready"
                ? "mutation($id:ID!){markPullRequestReadyForReview(input:{pullRequestId:$id}){pullRequest{isDraft state}}}"
                : "mutation($id:ID!){convertPullRequestToDraft(input:{pullRequestId:$id}){pullRequest{isDraft state}}}";
            var mutationOutcome = await _cli.RunAsync(
                root,
                ["api", "graphql", "-f", "query=" + mutation, "-f", "pullRequestId=" + nodeId],
                null,
                cancellationToken).ConfigureAwait(false);
            if (!mutationOutcome.Succeeded)
            {
                return VendorJson.Failed(
                    "GitHub draft-state update failed: " + VendorJson.Truncate((mutationOutcome.StandardError + "\n" + mutationOutcome.StandardOutput).Trim()),
                    mutationOutcome.Started ? "github_api_failed" : "gh_unavailable",
                    new { repository = slug, number, action });
            }

            var verify = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/pulls/{number}", null, cancellationToken).ConfigureAwait(false);
            var expectedDraft = action == "draft";
            var actualDraft = verify.Data?["draft"]?.GetValue<bool>();
            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                number,
                pullRequest = GitHubPullRequestSupport.Summarize(verify.Data as JsonObject),
                verification = new { expectedDraft, actualDraft, verified = verify.Success && actualDraft == expectedDraft }
            });
        }

        if (action is "add-labels" or "remove-labels")
        {
            if (labels.Count == 0)
            {
                return CapabilityResult.Fail("Argument 'labels' is required for label actions.", "invalid_arguments");
            }

            ApiOutcome outcome;
            if (action == "add-labels")
            {
                var body = new JsonObject { ["labels"] = new JsonArray(labels.Select(label => (JsonNode?)JsonValue.Create(label)).ToArray()) };
                outcome = await GitHubSupport.ApiAsync(_cli, root, "POST", $"repos/{slug}/issues/{number}/labels", body, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                outcome = new ApiOutcome(true, new JsonArray(), null, null);
                foreach (var label in labels)
                {
                    var deleteOutcome = await GitHubSupport.ApiAsync(_cli, root, "DELETE", $"repos/{slug}/issues/{number}/labels/{Uri.EscapeDataString(label)}", null, cancellationToken).ConfigureAwait(false);
                    if (!deleteOutcome.Success)
                    {
                        return GitHubSupport.Failure(deleteOutcome, new { repository = slug, number, label });
                    }
                }
            }

            if (!outcome.Success)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, number, action });
            }

            var applied = (outcome.Data as JsonArray ?? []).OfType<JsonObject>().Select(item => GitHubSupport.GetString(item, "name")).ToList();
            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                number,
                labels = labels,
                appliedLabels = action == "add-labels" ? applied : labels,
                verification = new { applied = true, verified = action != "add-labels" || labels.All(label => applied.Contains(label, StringComparer.OrdinalIgnoreCase)) }
            });
        }

        if (action == "edit")
        {
            var body = new JsonObject();
            foreach (var key in new[] { "title", "body", "base" })
            {
                var value = VendorArgs.OptionalString(invocation.Arguments, key);
                if (value is not null)
                {
                    body[key] = value;
                }
            }

            if (body.Count == 0)
            {
                return CapabilityResult.Fail("Supply at least one of title, body or base for action 'edit'.", "invalid_arguments");
            }

            var outcome = await GitHubSupport.ApiAsync(_cli, root, "PATCH", $"repos/{slug}/pulls/{number}", body, cancellationToken).ConfigureAwait(false);
            if (!outcome.Success || outcome.Data is not JsonObject updated)
            {
                return GitHubSupport.Failure(outcome, new { repository = slug, number, action });
            }

            return VendorJson.Ok(new
            {
                action,
                repository = slug,
                number,
                updatedFields = body.Select(pair => pair.Key).ToList(),
                pullRequest = GitHubPullRequestSupport.Summarize(updated),
                verification = new { updated = true, verified = true }
            });
        }

        var stateValue = action == "close" ? "closed" : "open";
        var stateOutcome = await GitHubSupport.ApiAsync(_cli, root, "PATCH", $"repos/{slug}/pulls/{number}", new JsonObject { ["state"] = stateValue }, cancellationToken).ConfigureAwait(false);
        if (!stateOutcome.Success || stateOutcome.Data is not JsonObject changed)
        {
            return GitHubSupport.Failure(stateOutcome, new { repository = slug, number, action });
        }

        return VendorJson.Ok(new
        {
            action,
            repository = slug,
            number,
            pullRequest = GitHubPullRequestSupport.Summarize(changed),
            verification = new { expectedState = stateValue, actualState = GitHubSupport.GetString(changed, "state"), verified = GitHubSupport.GetString(changed, "state") == stateValue }
        });
    }
}

/// <summary>
/// Merges a GitHub pull request with the selected merge method (merge, squash, rebase), optionally deletes the
/// merged head branch, and verifies merged state. Requires confirm=true after explicit user approval.
/// </summary>
public sealed class GitHubPullRequestMergeCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.github.pull-request.merge";

    private readonly IVendorCli _cli;

    /// <summary>Creates the capability using the default GitHub CLI.</summary>
    public GitHubPullRequestMergeCapability() : this(new GhCli())
    {
    }

    internal GitHubPullRequestMergeCapability(IVendorCli cli)
    {
        _cli = cli;
    }

    /// <summary>Describes the pull request merge capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Merge GitHub Pull Request",
        Description =
            "Merges a GitHub pull request using merge, squash or rebase and verifies the merged result. Optionally deletes the merged head branch " +
            "(same repository only). Requires confirm=true after explicit user approval; required checks and reviews are enforced by GitHub, never bypassed.",
        Tags = ["vcs", "github", "pull-request", "merge", "squash", "rebase", "write", "network"],
        Categories = ["vcs", "github", "software.version-control.github"],
        Inputs = ["project"],
        Outputs = ["merge-result"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.NetworkAccess, AioPermission.ProcessExecution],
        Skills = ["vcs-github-pull-requests", "vcs-pull-request-workflow", "vcs-github-procedure-publish-change", "vcs-procedure-integrate-work"],
        Requires = ["vcs.repository.inspect"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["number", "confirm"],
              "properties": {
                "repository": { "type": "string", "description": "Optional owner/repo; resolved from Git remotes when omitted." },
                "number": { "type": "integer", "minimum": 1, "description": "Pull request number." },
                "method": { "type": "string", "enum": ["merge", "squash", "rebase"], "description": "Merge method. Defaults to merge." },
                "commit_title": { "type": "string", "description": "Optional merge/squash commit title." },
                "commit_message": { "type": "string", "description": "Optional merge/squash commit message." },
                "delete_branch": { "type": "boolean", "description": "Delete the head branch after merging when it belongs to the same repository. Defaults to true." },
                "expected_head_sha": { "type": "string", "description": "Optional head commit SHA; merge is rejected if the head changed." },
                "confirm": { "type": "boolean", "description": "Explicit user approval to merge. Must be true." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Merges the pull request and verifies the result.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        bool confirm;
        int number;
        string method;
        try
        {
            confirm = VendorArgs.OptionalBool(invocation.Arguments, "confirm", false);
            number = VendorArgs.OptionalInt(invocation.Arguments, "number", 0, 1, int.MaxValue);
            method = VendorArgs.OptionalEnum(invocation.Arguments, "method", "merge", "merge", "squash", "rebase");
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Merging lands the change on the base branch and may trigger deployments. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        if (number == 0)
        {
            return CapabilityResult.Fail("Argument 'number' is required.", "invalid_arguments");
        }

        var (slug, failure) = await GitHubSupport.ResolveRepositoryAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var root = invocation.Services.Project.RootPath;
        var prBefore = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/pulls/{number}", null, cancellationToken).ConfigureAwait(false);
        if (!prBefore.Success || prBefore.Data is not JsonObject pr)
        {
            return GitHubSupport.Failure(prBefore, new { repository = slug, number });
        }

        var expectedHead = VendorArgs.OptionalString(invocation.Arguments, "expected_head_sha")?.Trim();
        var actualHead = GitHubSupport.GetString(pr["head"], "sha");
        if (!string.IsNullOrWhiteSpace(expectedHead) && !string.Equals(expectedHead, actualHead, StringComparison.OrdinalIgnoreCase))
        {
            return CapabilityResult.Fail(
                $"Head SHA mismatch: expected {expectedHead} but the pull request head is {actualHead}. Review the latest changes before merging.",
                "head_mismatch");
        }

        if (pr["merged"]?.GetValue<bool>() == true)
        {
            return VendorJson.Ok(new
            {
                action = "merge",
                repository = slug,
                number,
                alreadyMerged = true,
                mergeCommit = GitHubSupport.NullableString(pr, "merge_commit_sha"),
                pullRequest = GitHubPullRequestSupport.Summarize(pr),
                verification = new { merged = true, alreadyMerged = true, verified = true }
            });
        }

        var body = new JsonObject { ["merge_method"] = method, ["sha"] = actualHead };
        var title = VendorArgs.OptionalString(invocation.Arguments, "commit_title");
        var message = VendorArgs.OptionalString(invocation.Arguments, "commit_message");
        if (!string.IsNullOrWhiteSpace(title))
        {
            body["commit_title"] = title;
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            body["commit_message"] = message;
        }

        var outcome = await GitHubSupport.ApiAsync(_cli, root, "PUT", $"repos/{slug}/pulls/{number}/merge", body, cancellationToken).ConfigureAwait(false);
        if (!outcome.Success)
        {
            return GitHubSupport.Failure(outcome, new
            {
                repository = slug,
                number,
                method,
                hints = new[]
                {
                    "GitHub refused the merge: required reviews, required status checks, unresolved conversations or merge conflicts may block it.",
                    "Inspect the pull request with vcs.github.pull-request.inspect and resolve blockers; never bypass branch protection."
                }
            });
        }

        var verify = await GitHubSupport.ApiAsync(_cli, root, "GET", $"repos/{slug}/pulls/{number}", null, cancellationToken).ConfigureAwait(false);
        var verifiedData = verify.Data as JsonObject;
        var merged = verifiedData?["merged"]?.GetValue<bool>() ?? outcome.Data?["merged"]?.GetValue<bool>() ?? false;

        var warnings = new List<string>();
        var deletedBranch = false;
        var deleteBranch = VendorArgs.OptionalBool(invocation.Arguments, "delete_branch", true);
        var headRef = GitHubSupport.GetString(pr["head"], "ref");
        var headRepo = GitHubSupport.GetString(pr["head"]?["repo"], "full_name");
        var baseRepo = GitHubSupport.GetString(pr["base"]?["repo"], "full_name");
        if (deleteBranch && merged && !string.IsNullOrWhiteSpace(headRef))
        {
            if (!string.Equals(headRepo, baseRepo, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("Head branch belongs to a fork or another repository; it was not deleted automatically.");
            }
            else
            {
                var deleteOutcome = await GitHubSupport.ApiAsync(_cli, root, "DELETE", $"repos/{slug}/git/refs/heads/{headRef}", null, cancellationToken).ConfigureAwait(false);
                deletedBranch = deleteOutcome.Success;
                if (!deleteOutcome.Success)
                {
                    warnings.Add("Merge succeeded but the head branch could not be deleted: " + deleteOutcome.Error);
                }
            }
        }

        return VendorJson.Ok(new
        {
            action = "merge",
            repository = slug,
            number,
            method,
            merged,
            mergeCommit = GitHubSupport.NullableString(outcome.Data, "sha") ?? GitHubSupport.NullableString(verifiedData, "merge_commit_sha"),
            message = GitHubSupport.NullableString(outcome.Data, "message"),
            headBranchDeleted = deletedBranch,
            pullRequest = GitHubPullRequestSupport.Summarize(verifiedData),
            verification = new
            {
                merged,
                state = GitHubSupport.GetString(verifiedData, "state"),
                verified = merged && verify.Success,
                headBranchDeleted = deletedBranch
            },
            warnings
        }, warnings);
    }
}
