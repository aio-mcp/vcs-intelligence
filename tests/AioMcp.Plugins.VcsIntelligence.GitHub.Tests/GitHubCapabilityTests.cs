namespace AioMcp.Plugins.VcsIntelligence.GitHub.Tests;

/// <summary>Tests for GitHub extension capabilities using a deterministic fake IVendorCli and manifest/registration checks.</summary>
public sealed class GitHubCapabilityTests
{
    /// <summary>Repository slug parsing accepts GitHub HTTPS/SSH/plain forms and rejects other hosts.</summary>
    [Fact]
    public void ParseSlug_handles_github_forms_and_rejects_other_hosts()
    {
        Assert.Equal("acme/demo", GitHubSupport.ParseSlug("https://github.com/acme/demo.git"));
        Assert.Equal("acme/demo", GitHubSupport.ParseSlug("git@github.com:acme/demo.git"));
        Assert.Equal("acme/demo", GitHubSupport.ParseSlug("ssh://git@github.com/acme/demo.git"));
        Assert.Equal("acme/demo", GitHubSupport.ParseSlug("acme/demo"));
        Assert.Null(GitHubSupport.ParseSlug("https://gitlab.com/acme/demo.git"));
        Assert.Null(GitHubSupport.ParseSlug("not a repo"));
        Assert.Null(GitHubSupport.ParseSlug(""));
    }

    /// <summary>Destructive repository administration actions require explicit confirmation and make no CLI calls without it.</summary>
    [Fact]
    public async Task Repository_manage_requires_confirmation_for_destructive_actions()
    {
        var cli = new FakeCli();
        var capability = new GitHubRepositoryManageCapability(cli);
        object[] cases =
        {
            new { action = "remove-branch-protection", repository = "acme/demo", branch = "main" },
            new { action = "remove-collaborator", repository = "acme/demo", name = "octocat" },
            new { action = "delete-webhook", repository = "acme/demo", hook_id = 5 }
        };
        foreach (var args in cases)
        {
            var result = await InvokeAsync(capability, args);
            Assert.False(result.Success);
            Assert.Equal("confirmation_required", result.ErrorCode);
        }

        Assert.Empty(cli.Calls);
    }

    /// <summary>Merging a pull request is gated by confirm and verified against a follow-up read.</summary>
    [Fact]
    public async Task Pull_request_merge_requires_confirm_and_verifies_result()
    {
        var cli = new FakeCli();
        var capability = new GitHubPullRequestMergeCapability(cli);
        var refused = await InvokeAsync(capability, new { repository = "acme/demo", number = 7 });
        Assert.False(refused.Success);
        Assert.Equal("confirmation_required", refused.ErrorCode);
        Assert.Empty(cli.Calls);

        var openPull = """{"number":7,"title":"Add feature","state":"open","draft":false,"merged":false,"node_id":"PR_1","head":{"ref":"feature/x","sha":"abc123","repo":{"full_name":"acme/demo"}},"base":{"ref":"main","sha":"def456","repo":{"full_name":"acme/demo"}}}""";
        var mergedResponse = """{"sha":"merge123","merged":true,"message":"Pull Request successfully merged"}""";
        var mergedPull = """{"number":7,"title":"Add feature","state":"closed","draft":false,"merged":true,"merge_commit_sha":"merge123","head":{"ref":"feature/x","sha":"abc123","repo":{"full_name":"acme/demo"}},"base":{"ref":"main","sha":"def456","repo":{"full_name":"acme/demo"}}}""";
        cli.Queue.Enqueue(FakeCli.Ok(openPull));
        cli.Queue.Enqueue(FakeCli.Ok(mergedResponse));
        cli.Queue.Enqueue(FakeCli.Ok(mergedPull));

        var result = await InvokeAsync(capability, new { repository = "acme/demo", number = 7, method = "squash", delete_branch = false, confirm = true });
        Assert.True(result.Success, result.Error);
        Assert.True(result.Output!["merged"]!.GetValue<bool>());
        Assert.Equal("merge123", result.Output["mergeCommit"]!.GetValue<string>());
        Assert.True(result.Output["verification"]!["verified"]!.GetValue<bool>());
        Assert.Contains(cli.Calls, call => call.Contains("repos/acme/demo/pulls/7/merge") && call.Contains("PUT"));
        Assert.Contains(cli.StandardInputs, input => input is not null && input.Contains("\"merge_method\":\"squash\"") && input.Contains("\"sha\":\"abc123\""));
    }

    /// <summary>Pull request inspection returns files, reviews and check-run summary counts.</summary>
    [Fact]
    public async Task Pull_request_inspect_returns_files_reviews_and_checks()
    {
        var cli = new FakeCli();
        cli.Queue.Enqueue(FakeCli.Ok("""{"number":3,"title":"Refactor","state":"open","draft":false,"merged":false,"head":{"ref":"feature/a","sha":"headsha","repo":{"full_name":"acme/demo"}},"base":{"ref":"main","sha":"basesha","repo":{"full_name":"acme/demo"}}}"""));
        cli.Queue.Enqueue(FakeCli.Ok("""[{"filename":"src/app.cs","status":"modified","additions":3,"deletions":1,"changes":4,"patch":"@@ -1 +1 @@\n-old\n+new"}]"""));
        cli.Queue.Enqueue(FakeCli.Ok("""[{"id":11,"user":{"login":"reviewer"},"state":"APPROVED","body":"Looks good","submitted_at":"2026-01-01T00:00:00Z"}]"""));
        cli.Queue.Enqueue(FakeCli.Ok("""{"total_count":2,"check_runs":[{"name":"build","status":"completed","conclusion":"success"},{"name":"test","status":"in_progress","conclusion":null}]}"""));
        var result = await InvokeAsync(new GitHubPullRequestInspectCapability(cli), new { repository = "acme/demo", number = 3 });
        Assert.True(result.Success, result.Error);
        Assert.Single(result.Output!["files"]!.AsArray());
        Assert.Equal("src/app.cs", result.Output["files"]![0]!["filename"]!.GetValue<string>());
        Assert.Single(result.Output["reviews"]!.AsArray());
        Assert.Equal(1, result.Output["summary"]!["approvals"]!.GetValue<int>());
        Assert.Equal(1, result.Output["summary"]!["checksPassing"]!.GetValue<int>());
        Assert.Equal(1, result.Output["summary"]!["checksPending"]!.GetValue<int>());
    }

    /// <summary>Actions log inspection keeps only the requested tail of the log and reports truncation.</summary>
    [Fact]
    public async Task Actions_logs_keeps_tail_and_reports_truncation()
    {
        var cli = new FakeCli();
        var log = new string('x', 5000) + "TAIL_MARKER";
        cli.Queue.Enqueue(FakeCli.Ok(log));
        var result = await InvokeAsync(new GitHubActionsInspectCapability(cli), new { repository = "acme/demo", action = "logs", run_id = 42, max_log_chars = 1000 });
        Assert.True(result.Success, result.Error);
        Assert.True(result.Output!["truncated"]!.GetValue<bool>());
        var returned = result.Output["log"]!.GetValue<string>();
        Assert.Equal(1000, returned.Length);
        Assert.EndsWith("TAIL_MARKER", returned);
        Assert.Contains("run", cli.Calls[0]);
        Assert.Contains("--log-failed", cli.Calls[0]);
    }

    /// <summary>Enabling Pages with workflow build type posts the expected body and verifies via follow-up GET.</summary>
    [Fact]
    public async Task Pages_configure_enable_workflow_posts_and_verifies()
    {
        var cli = new FakeCli();
        cli.Queue.Enqueue(FakeCli.Ok("""{"html_url":"https://acme.github.io/demo/","build_type":"workflow"}"""));
        cli.Queue.Enqueue(FakeCli.Ok("""{"html_url":"https://acme.github.io/demo/","build_type":"workflow","status":"building"}"""));
        var result = await InvokeAsync(new GitHubPagesConfigureCapability(cli), new { repository = "acme/demo", action = "enable", build_type = "workflow" });
        Assert.True(result.Success, result.Error);
        Assert.True(result.Output!["verification"]!["verified"]!.GetValue<bool>());
        Assert.Equal("workflow", result.Output["verification"]!["buildType"]?.GetValue<string>() ?? result.Output["buildType"]!.GetValue<string>());
        Assert.Contains(cli.Calls, call => call.Contains("repos/acme/demo/pages") && call.Contains("POST"));
        Assert.Contains(cli.StandardInputs, input => input is not null && input.Contains("\"build_type\":\"workflow\""));
    }

    /// <summary>Plugin registrations, manifest contributions, dependencies and permissions are consistent.</summary>
    [Fact]
    public void Plugin_registrations_match_manifest_and_dependencies()
    {
        var builder = new PluginBuilder();
        new GitHubPlugin().Configure(builder);
        Assert.Equal(15, builder.Capabilities.Count);
        Assert.Equal(9, builder.Skills.Count);
        Assert.Single(builder.Categories);
        var root = FindRepoRoot();
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "extensions", "github", "aio.plugin.json")))!;
        Assert.Equal("aio.vcs-intelligence.github", manifest["id"]!.GetValue<string>());
        Assert.Equal("AioMcp.Plugins.VcsIntelligence.GitHub.GitHubPlugin", manifest["entryType"]!.GetValue<string>());
        var dependency = manifest["dependencies"]!.AsArray().OfType<JsonObject>().FirstOrDefault(item => item["id"]?.GetValue<string>() == "aio.vcs-intelligence");
        Assert.NotNull(dependency);
        Assert.False(dependency!["optional"]!.GetValue<bool>());
        var manifestCapabilities = manifest["contributions"]!["capabilities"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet();
        Assert.True(manifestCapabilities.SetEquals(builder.Capabilities.Select(item => item.Descriptor.Id)));
        var manifestSkills = manifest["contributions"]!["skills"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet();
        Assert.True(manifestSkills.SetEquals(builder.Skills.Select(item => item.Descriptor.Id)));
        var manifestPermissions = manifest["permissions"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet();
        foreach (var registration in builder.Capabilities)
        {
            Assert.NotNull(registration.Descriptor.InputSchema);
            Assert.NotEmpty(registration.Descriptor.Tags);
            foreach (var permission in registration.Descriptor.Permissions)
            {
                Assert.Contains(permission.ToString(), manifestPermissions);
            }
        }

        foreach (var skill in builder.Skills)
        {
            Assert.True(skill.Descriptor.Instructions.Length > 100, skill.Descriptor.Id);
        }
    }

    private static async Task<CapabilityResult> InvokeAsync(ICapability capability, object arguments)
    {
        var context = new TestContext();
        var invocation = new CapabilityInvocation
        {
            ExecutionId = "test-exec",
            CapabilityId = capability.Describe().Id,
            Arguments = AioJson.FromObject(arguments),
            Services = context,
            Execution = new TestExecution { Context = context }
        };
        return await capability.ExecuteAsync(invocation, CancellationToken.None);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "extensions", "github")) && File.Exists(Path.Combine(directory.FullName, "VcsIntelligence.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}

internal sealed class FakeCli : IVendorCli
{
    public Queue<CliOutcome> Queue { get; } = new();
    public List<IReadOnlyList<string>> Calls { get; } = new();
    public List<string?> StandardInputs { get; } = new();

    public static CliOutcome Ok(string standardOutput) => new(0, standardOutput, string.Empty, false);

    public Task<CliOutcome> RunAsync(string workingDirectory, IReadOnlyList<string> arguments, string? standardInput, CancellationToken cancellationToken)
    {
        Calls.Add(arguments.ToList());
        StandardInputs.Add(standardInput);
        var outcome = Queue.Count > 0 ? Queue.Dequeue() : new CliOutcome(1, string.Empty, "no fake response queued", false);
        return Task.FromResult(outcome);
    }
}

internal sealed class TestContext : IPluginContext
{
    private readonly ProjectStub _project = new();

    public string PluginId => "aio.vcs-intelligence.github";
    public IPluginStorage Storage => throw new NotSupportedException();
    public IPluginLogger Logger => throw new NotSupportedException();
    public IProjectContext Project => _project;
    public JsonElement Configuration => default;
    public AIO.Sdk.Eventing.IEventBus Events => throw new NotSupportedException();
    public bool HasPermission(AioPermission permission) => true;

    private sealed class ProjectStub : IProjectContext
    {
        public string RootPath => Path.GetTempPath();
        public string Name => "github-tests";
        public string? ConfigPath => null;
        public string ResolvePath(string path) => Path.GetFullPath(Path.Combine(RootPath, path));
        public bool IsPathWithinProject(string path) => true;
    }
}

internal sealed class TestExecution : IExecutionContext
{
    public string ExecutionId => "test-exec";
    public string TaskId => "test-task";
    public string ParentExecutionId => string.Empty;
    public IProjectContext Project => Context.Project;
    public IPluginContext Context { get; set; } = null!;
    public Task<CapabilityResult> InvokeAsync(string capabilityId, JsonElement? arguments, CancellationToken cancellationToken) =>
        Task.FromResult(CapabilityResult.Fail("not available in test", "capability_not_found"));
    public void ReportProgress(double percent, string? message) { }
    public void SetValue(string key, JsonNode? value) { }
    public bool TryGetValue(string key, out JsonNode? value) { value = null; return false; }
    public IReadOnlyDictionary<string, JsonNode?> SnapshotValues() => new Dictionary<string, JsonNode?>();
}
