namespace AioMcp.Plugins.VcsIntelligence.GitLab.Tests;

/// <summary>Tests for GitLab extension capabilities using a deterministic fake IVendorCli and manifest/registration checks.</summary>
public sealed class GitLabCapabilityTests
{
    /// <summary>Project slug parsing supports nested groups, ssh/https forms and rejects other hosts.</summary>
    [Fact]
    public void ParseSlug_handles_subgroups_and_rejects_other_hosts()
    {
        Assert.Equal("group/sub/project", GitLabSupport.ParseSlug("https://gitlab.com/group/sub/project.git"));
        Assert.Equal("group/sub/project", GitLabSupport.ParseSlug("git@gitlab.com:group/sub/project.git"));
        Assert.Equal("group/sub/project", GitLabSupport.ParseSlug("ssh://git@gitlab.com/group/sub/project.git"));
        Assert.Equal("group/demo", GitLabSupport.ParseSlug("group/demo"));
        Assert.Null(GitLabSupport.ParseSlug("https://github.com/acme/demo.git"));
        Assert.Null(GitLabSupport.ParseSlug("onlyone"));
    }

    /// <summary>Removal actions in project management require explicit confirmation and make no CLI calls without it.</summary>
    [Fact]
    public async Task Project_manage_requires_confirmation_for_removals()
    {
        var cli = new FakeCli();
        var capability = new GitLabProjectManageCapability(cli);
        object[] cases =
        [
            new { action = "unprotect-branch", project = "group/demo", branch = "main" },
            new { action = "remove-member", project = "group/demo", name = "alice" }
        ];
        foreach (var args in cases)
        {
            var result = await InvokeAsync(capability, args);
            Assert.False(result.Success);
            Assert.Equal("confirmation_required", result.ErrorCode);
        }

        Assert.Empty(cli.Calls);
    }

    /// <summary>Merging a merge request requires confirm, encodes the project path and verifies merged state.</summary>
    [Fact]
    public async Task Merge_request_merge_requires_confirm_and_verifies()
    {
        var cli = new FakeCli();
        var capability = new GitLabMergeRequestMergeCapability(cli);
        var refused = await InvokeAsync(capability, new { project = "group/demo", iid = 5 });
        Assert.False(refused.Success);
        Assert.Equal("confirmation_required", refused.ErrorCode);
        Assert.Empty(cli.Calls);

        cli.Queue.Enqueue(FakeCli.Ok("""{"iid":5,"state":"opened","title":"Feature","sha":"abc123","source_branch":"feature/x","target_branch":"main"}"""));
        cli.Queue.Enqueue(FakeCli.Ok("""{"iid":5,"state":"merged","title":"Feature","sha":"abc123","merge_commit_sha":"merge999","source_branch":"feature/x","target_branch":"main"}"""));
        cli.Queue.Enqueue(FakeCli.Ok("""{"iid":5,"state":"merged","title":"Feature","sha":"abc123","merge_commit_sha":"merge999","source_branch":"feature/x","target_branch":"main"}"""));
        var result = await InvokeAsync(capability, new { project = "group/demo", iid = 5, delete_branch = true, confirm = true });
        Assert.True(result.Success, result.Error);
        Assert.True(result.Output!["merged"]!.GetValue<bool>());
        Assert.Equal("merge999", result.Output["mergeCommit"]!.GetValue<string>());
        Assert.True(result.Output["verification"]!["verified"]!.GetValue<bool>());
        Assert.Contains(cli.Calls, call => call.Contains("projects/group%2Fdemo/merge_requests/5/merge") && call.Contains("PUT"));
        Assert.Contains(cli.StandardInputs, input => input is not null && input.Contains("\"should_remove_source_branch\":true") && input.Contains("\"sha\":\"abc123\""));
    }

    /// <summary>Creating a merge request infers the source branch from vcs.status.inspect, target from project, and supports draft titles.</summary>
    [Fact]
    public async Task Merge_request_create_infers_branches_and_verifies_draft_state()
    {
        var cli = new FakeCli();
        cli.Queue.Enqueue(FakeCli.Ok("""{"default_branch":"main"}"""));
        cli.Queue.Enqueue(FakeCli.Ok("""{"iid":9,"state":"opened","draft":true,"title":"Draft: Add feature","source_branch":"feature/x","target_branch":"main","web_url":"https://gitlab.com/group/demo/-/merge_requests/9"}"""));
        cli.Queue.Enqueue(FakeCli.Ok("""{"iid":9,"state":"opened","draft":true,"title":"Draft: Add feature","source_branch":"feature/x","target_branch":"main","web_url":"https://gitlab.com/group/demo/-/merge_requests/9"}"""));
        var context = new TestContext(Path.GetTempPath());
        var execution = new TestExecution { Context = context };
        execution.Results["vcs.status.inspect"] = CapabilityResult.Ok(new JsonObject { ["status"] = new JsonObject { ["branch"] = "feature/x" } });
        var result = await InvokeAsync(new GitLabMergeRequestCreateCapability(cli), new { project = "group/demo", title = "Add feature", draft = true }, execution, context);
        Assert.True(result.Success, result.Error);
        Assert.True(result.Output!["verification"]!["verified"]!.GetValue<bool>());
        Assert.Equal("feature/x", result.Output["mergeRequest"]!["sourceBranch"]!.GetValue<string>());
        Assert.Equal("main", result.Output["mergeRequest"]!["targetBranch"]!.GetValue<string>());
        Assert.True(result.Output["mergeRequest"]!["draft"]!.GetValue<bool>());
        Assert.Contains(cli.Calls, call => call.Contains("projects/group%2Fdemo/merge_requests") && call.Contains("POST"));
        Assert.Contains(cli.StandardInputs, input => input is not null && input.Contains("\"title\":\"Draft: Add feature\"") && input.Contains("\"source_branch\":\"feature/x\""));
    }

    /// <summary>CI lint reads .gitlab-ci.yml from the project root, posts it to the lint API and reports errors.</summary>
    [Fact]
    public async Task Pipeline_lint_posts_project_config_and_returns_errors()
    {
        var root = Path.Combine(Path.GetTempPath(), "gitlab-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var yaml = "stages:\n  - test\njob:\n  script:\n    - echo hi\n";
            File.WriteAllText(Path.Combine(root, ".gitlab-ci.yml"), yaml);
            var cli = new FakeCli();
            cli.Queue.Enqueue(FakeCli.Ok("""{"valid":false,"errors":["jobs:test script is missing"],"warnings":["deprecated keyword"],"jobs":["test"]}"""));
            var context = new TestContext(root);
            var result = await InvokeAsync(new GitLabPipelineInspectCapability(cli), new { project = "group/demo", action = "lint" }, null, context);
            Assert.True(result.Success, result.Error);
            Assert.False(result.Output!["valid"]!.GetValue<bool>());
            Assert.Single(result.Output["errors"]!.AsArray());
            Assert.Single(result.Output["warnings"]!.AsArray());
            Assert.Contains(cli.Calls, call => call.Contains("projects/group%2Fdemo/ci/lint") && call.Contains("POST"));
            Assert.Contains(cli.StandardInputs, input => input is not null && input.Contains("stages:"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Plugin registrations, manifest contributions, dependencies and permissions are consistent.</summary>
    [Fact]
    public void Plugin_registrations_match_manifest_and_dependencies()
    {
        var builder = new PluginBuilder();
        new GitLabPlugin().Configure(builder);
        Assert.Equal(13, builder.Capabilities.Count);
        Assert.Equal(9, builder.Skills.Count);
        Assert.Single(builder.Categories);
        var root = FindRepoRoot();
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "extensions", "gitlab", "aio.plugin.json")))!;
        Assert.Equal("aio.vcs-intelligence.gitlab", manifest["id"]!.GetValue<string>());
        Assert.Equal("AioMcp.Plugins.VcsIntelligence.GitLab.GitLabPlugin", manifest["entryType"]!.GetValue<string>());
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

    private static async Task<CapabilityResult> InvokeAsync(ICapability capability, object arguments, TestExecution? execution = null, TestContext? context = null)
    {
        context ??= new TestContext(Path.GetTempPath());
        execution ??= new TestExecution { Context = context };
        execution.Context = context;
        var invocation = new CapabilityInvocation
        {
            ExecutionId = "test-exec",
            CapabilityId = capability.Describe().Id,
            Arguments = AioJson.FromObject(arguments),
            Services = context,
            Execution = execution
        };
        return await capability.ExecuteAsync(invocation, CancellationToken.None);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "extensions", "gitlab")) && File.Exists(Path.Combine(directory.FullName, "VcsIntelligence.slnx")))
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
    private readonly ProjectStub _project;

    public TestContext(string root)
    {
        _project = new ProjectStub(root);
    }

    public string PluginId => "aio.vcs-intelligence.gitlab";
    public IPluginStorage Storage => throw new NotSupportedException();
    public IPluginLogger Logger => throw new NotSupportedException();
    public IProjectContext Project => _project;
    public JsonElement Configuration => default;
    public AIO.Sdk.Eventing.IEventBus Events => throw new NotSupportedException();
    public bool HasPermission(AioPermission permission) => true;

    private sealed class ProjectStub : IProjectContext
    {
        public ProjectStub(string root)
        {
            RootPath = Path.GetFullPath(root);
        }

        public string RootPath { get; }
        public string Name => "gitlab-tests";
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
    public Dictionary<string, CapabilityResult> Results { get; } = new();
    public Task<CapabilityResult> InvokeAsync(string capabilityId, JsonElement? arguments, CancellationToken cancellationToken) =>
        Task.FromResult(Results.TryGetValue(capabilityId, out var result)
            ? result
            : CapabilityResult.Fail("not available in test", "capability_not_found"));
    public void ReportProgress(double percent, string? message) { }
    public void SetValue(string key, JsonNode? value) { }
    public bool TryGetValue(string key, out JsonNode? value) { value = null; return false; }
    public IReadOnlyDictionary<string, JsonNode?> SnapshotValues() => new Dictionary<string, JsonNode?>();
}
