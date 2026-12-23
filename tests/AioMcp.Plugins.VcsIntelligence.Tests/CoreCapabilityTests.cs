namespace AioMcp.Plugins.VcsIntelligence.Tests;

/// <summary>Integration and registration tests for the core VCS plugin against real temporary Git repositories.</summary>
public sealed class CoreCapabilityTests
{
    /// <summary>Repository discovery and structured status across clean, untracked, staged and unstaged states.</summary>
    [Fact]
    public async Task Repository_inspect_and_status_report_repository_state()
    {
        using var fixture = new GitFixture();
        var inspect = await fixture.RunAsync(new VcsRepositoryInspectCapability());
        Assert.True(inspect.Success, inspect.Error);
        Assert.Equal("main", inspect.Output!["current"]!["branch"]!.GetValue<string>());
        Assert.EndsWith(Path.GetFileName(fixture.Root), inspect.Output["repository"]!["root"]!.GetValue<string>());
        Assert.Equal("conventional", inspect.Output["conventions"]!["commitMessage"]!["style"]!.GetValue<string>());

        var status = await fixture.RunAsync(new VcsStatusCapability());
        Assert.True(status.Success, status.Error);
        Assert.True(status.Output!["status"]!["clean"]!.GetValue<bool>());

        fixture.Write("notes.txt", "hello\n");
        status = await fixture.RunAsync(new VcsStatusCapability());
        Assert.False(status.Output!["status"]!["clean"]!.GetValue<bool>());
        Assert.Contains("notes.txt", status.Output["status"]!["untracked"]!.AsArray().Select(node => node!.GetValue<string>()));

        fixture.GitCli("add", "notes.txt");
        fixture.Write("README.md", "# changed\n");
        status = await fixture.RunAsync(new VcsStatusCapability());
        Assert.Single(status.Output!["status"]!["staged"]!.AsArray());
        Assert.Single(status.Output["status"]!["unstaged"]!.AsArray());
        Assert.Empty(status.Output["status"]!["untracked"]!.AsArray());
    }

    /// <summary>Commit validation rejects and accepts messages, and commit creation verifies HEAD advancement and cleanliness.</summary>
    [Fact]
    public async Task Commit_validation_and_creation_verify_head_and_clean_state()
    {
        using var fixture = new GitFixture();
        var invalid = await fixture.RunAsync(new VcsCommitValidateCapability(), new { message = "not a conventional message", convention = "conventional" });
        Assert.True(invalid.Success, invalid.Error);
        Assert.False(invalid.Output!["valid"]!.GetValue<bool>());
        Assert.NotEmpty(invalid.Output["errors"]!.AsArray());

        var valid = await fixture.RunAsync(new VcsCommitValidateCapability(), new { message = "feat(core): add deterministic validation\n\nExplain why the change is needed.\n", convention = "conventional" });
        Assert.True(valid.Success, valid.Error);
        Assert.True(valid.Output!["valid"]!.GetValue<bool>());
        Assert.Equal("feat", valid.Output["parsed"]!["type"]!.GetValue<string>());

        var tooLong = await fixture.RunAsync(new VcsCommitValidateCapability(), new { message = "feat: " + new string('x', 80) });
        Assert.False(tooLong.Output!["valid"]!.GetValue<bool>());
        Assert.Contains(tooLong.Output["errors"]!.AsArray(), issue => issue!["code"]!.GetValue<string>() == "subject_too_long");

        fixture.Write("src/app.txt", "content\n");
        var nothingStaged = await fixture.RunAsync(new VcsCommitCreateCapability(), new { message = "feat: add app file" });
        Assert.False(nothingStaged.Success);
        Assert.Equal("nothing_staged", nothingStaged.ErrorCode);

        var invalidCommit = await fixture.RunAsync(new VcsCommitCreateCapability(), new { message = "bad", paths = new[] { "src/app.txt" }, convention = "conventional" });
        Assert.False(invalidCommit.Success);
        Assert.Equal("commit_message_invalid", invalidCommit.ErrorCode);

        var commit = await fixture.RunAsync(new VcsCommitCreateCapability(), new { message = "feat: add app file\n", paths = new[] { "src/app.txt" } });
        Assert.True(commit.Success, commit.Error);
        Assert.True(commit.Output!["committed"]!.GetValue<bool>());
        Assert.True(commit.Output["verification"]!["headChanged"]!.GetValue<bool>());
        Assert.True(commit.Output["status"]!["clean"]!.GetValue<bool>());
        Assert.Equal("feat: add app file", commit.Output["commit"]!["subject"]!.GetValue<string>());

        fixture.Write("other.txt", "other\n");
        var stageAll = await fixture.RunAsync(new VcsCommitCreateCapability(), new { message = "chore: add other file", stage_all = true });
        Assert.True(stageAll.Success, stageAll.Error);
        Assert.True(stageAll.Output!["committed"]!.GetValue<bool>());
    }

    /// <summary>The composite feature-start workflow composes core capabilities, blocks dirty trees and verifies the new branch.</summary>
    [Fact]
    public async Task Feature_workflow_creates_branch_and_blocks_dirty_tree()
    {
        using var fixture = new GitFixture();
        var context = fixture.Context;
        var execution = new FakeExecution { Context = context };
        execution.Capabilities["vcs.repository.inspect"] = new VcsRepositoryInspectCapability();
        execution.Capabilities["vcs.status.inspect"] = new VcsStatusCapability();
        execution.Capabilities["vcs.branch.manage"] = new VcsBranchManageCapability();
        var workflow = new VcsWorkflowStartFeatureCapability();

        var started = await fixture.RunAsync(workflow, new { branch = "feature/demo-task" }, execution);
        Assert.True(started.Success, started.Error);
        Assert.True(started.Output!["started"]!.GetValue<bool>());
        Assert.Equal("main", started.Output["previousBranch"]!.GetValue<string>());
        Assert.Equal("feature/demo-task", started.Output["currentBranch"]!.GetValue<string>());
        Assert.True(started.Output["verification"]!["verified"]!.GetValue<bool>());

        fixture.Write("README.md", "# modified\n");
        var blocked = await fixture.RunAsync(workflow, new { branch = "feature/second" }, execution);
        Assert.False(blocked.Success);
        Assert.Equal("working_tree_dirty", blocked.ErrorCode);

        fixture.GitCli("checkout", "--", "README.md");
        var branches = await fixture.RunAsync(new VcsBranchManageCapability(), new { action = "list" });
        Assert.True(branches.Success, branches.Error);
        Assert.Equal("feature/demo-task", branches.Output!["currentBranch"]!.GetValue<string>());
        Assert.Contains(branches.Output["local"]!.AsArray(), branch => branch!["name"]!.GetValue<string>() == "main");

        var switched = await fixture.RunAsync(new VcsBranchManageCapability(), new { action = "switch", name = "main" });
        Assert.True(switched.Success, switched.Error);
        var deleted = await fixture.RunAsync(new VcsBranchManageCapability(), new { action = "delete", name = "feature/demo-task" });
        Assert.True(deleted.Success, deleted.Error);
        Assert.True(deleted.Output!["verification"]!["deleted"]!.GetValue<bool>());
    }

    /// <summary>Review detects secret-like assignments and composes CodeIntelligence diagnostics when available.</summary>
    [Fact]
    public async Task Diff_review_flags_secrets_and_composes_codeintelligence()
    {
        using var fixture = new GitFixture();
        fixture.Write("src/config.cs", "var password = \"supersecretvalue\";\n");
        fixture.GitCli("add", "src/config.cs");

        var diff = await fixture.RunAsync(new VcsDiffInspectCapability(), new { scope = "staged" });
        Assert.True(diff.Success, diff.Error);
        Assert.True(diff.Output!["hasChanges"]!.GetValue<bool>());
        Assert.Equal("src/config.cs", diff.Output["files"]![0]!["path"]!.GetValue<string>());
        Assert.Contains("supersecretvalue", diff.Output["patch"]!.GetValue<string>());

        var review = await fixture.RunAsync(new VcsReviewChangesCapability(), new { scope = "staged", analyze = false });
        Assert.True(review.Success, review.Error);
        var findings = review.Output!["findings"]!.AsArray();
        Assert.Contains(findings, finding => finding!["rule"]!.GetValue<string>() == "vcs.review.secret-assignment" && finding["severity"]!.GetValue<string>() == "high");
        Assert.False(review.Output["summary"]!["codeIntelligenceAnalyzed"]!.GetValue<bool>());

        var context = fixture.Context;
        var execution = new FakeExecution { Context = context };
        execution.Results["codeintelligence.csharp.diagnostics"] = CapabilityResult.Ok(new JsonObject { ["diagnostics"] = new JsonArray() });
        var analyzed = await fixture.RunAsync(new VcsReviewChangesCapability(), new { scope = "staged", analyze = true }, execution);
        Assert.True(analyzed.Success, analyzed.Error);
        Assert.True(analyzed.Output!["summary"]!["codeIntelligenceAnalyzed"]!.GetValue<bool>());
        Assert.Equal("analyzed", analyzed.Output["codeIntelligence"]!["status"]!.GetValue<string>());
    }

    /// <summary>Merge conflicts are detected structurally, resolved with confirmation, continued and verified.</summary>
    [Fact]
    public async Task Merge_conflict_is_detected_resolved_and_verified()
    {
        using var fixture = new GitFixture();
        fixture.Write("shared.txt", "base\n");
        fixture.GitCli("add", "shared.txt");
        fixture.GitCli("commit", "-m", "feat: add shared base");
        var branch = new VcsBranchManageCapability();
        var integrate = new VcsIntegrateCapability();
        var inspect = new VcsConflictInspectCapability();
        var resolve = new VcsConflictResolveCapability();

        Assert.True((await fixture.RunAsync(branch, new { action = "create", name = "feature/conflict" })).Success);
        fixture.Write("shared.txt", "feature\n");
        fixture.GitCli("add", "shared.txt");
        fixture.GitCli("commit", "-m", "feat: feature change");
        Assert.True((await fixture.RunAsync(branch, new { action = "switch", name = "main" })).Success);
        fixture.Write("shared.txt", "main\n");
        fixture.GitCli("add", "shared.txt");
        fixture.GitCli("commit", "-m", "fix: main change");

        var merge = await fixture.RunAsync(integrate, new { action = "merge", @ref = "feature/conflict" });
        Assert.True(merge.Success, merge.Error);
        Assert.False(merge.Output!["completed"]!.GetValue<bool>());
        Assert.Equal("conflicts", merge.Output["outcome"]!.GetValue<string>());

        var conflicts = await fixture.RunAsync(inspect);
        Assert.True(conflicts.Success, conflicts.Error);
        Assert.Equal(1, conflicts.Output!["conflictCount"]!.GetValue<int>());
        Assert.Equal(3, conflicts.Output["conflicts"]![0]!["stages"]!.AsArray().Count);
        Assert.Contains("merge", conflicts.Output["operationsInProgress"]!.AsArray().Select(node => node!.GetValue<string>()));

        var refused = await fixture.RunAsync(resolve, new { action = "take_ours", paths = new[] { "shared.txt" } });
        Assert.False(refused.Success);
        Assert.Equal("confirmation_required", refused.ErrorCode);

        var resolved = await fixture.RunAsync(resolve, new { action = "take_ours", paths = new[] { "shared.txt" }, confirm = true });
        Assert.True(resolved.Success, resolved.Error);
        Assert.Equal(0, resolved.Output!["remainingCount"]!.GetValue<int>());
        Assert.Equal("main\n", fixture.Read("shared.txt"));

        var continued = await fixture.RunAsync(integrate, new { action = "continue" });
        Assert.True(continued.Success, continued.Error);
        Assert.True(continued.Output!["completed"]!.GetValue<bool>());
        var status = await fixture.RunAsync(new VcsStatusCapability());
        Assert.True(status.Output!["status"]!["clean"]!.GetValue<bool>());
        Assert.Empty(status.Output["status"]!["operationsInProgress"]!.AsArray());
    }

    /// <summary>History, tags, stash and ignore management return structured state and enforce confirmations.</summary>
    [Fact]
    public async Task History_tags_stash_and_ignore_operations_verify()
    {
        using var fixture = new GitFixture();
        var tag = new VcsTagManageCapability();
        Assert.True((await fixture.RunAsync(tag, new { action = "create", name = "v1.0.0", message = "Release v1.0.0" })).Success);
        var tags = await fixture.RunAsync(tag, new { action = "list" });
        Assert.True(tags.Success, tags.Error);
        Assert.Equal(1, tags.Output!["count"]!.GetValue<int>());
        Assert.Equal("annotated", tags.Output["tags"]![0]!["type"]!.GetValue<string>());
        var refusedDelete = await fixture.RunAsync(tag, new { action = "delete", name = "v1.0.0" });
        Assert.False(refusedDelete.Success);
        Assert.Equal("confirmation_required", refusedDelete.ErrorCode);
        var deleted = await fixture.RunAsync(tag, new { action = "delete", name = "v1.0.0", confirm = true });
        Assert.True(deleted.Success, deleted.Error);
        Assert.True(deleted.Output!["verification"]!["deleted"]!.GetValue<bool>());

        var stash = new VcsStashManageCapability();
        fixture.Write("README.md", "# stash me\n");
        var pushed = await fixture.RunAsync(stash, new { action = "push", message = "wip readme" });
        Assert.True(pushed.Success, pushed.Error);
        Assert.True(pushed.Output!["stashed"]!.GetValue<bool>());
        var clean = await fixture.RunAsync(new VcsStatusCapability());
        Assert.True(clean.Output!["status"]!["clean"]!.GetValue<bool>());
        var listed = await fixture.RunAsync(stash, new { action = "list" });
        Assert.Equal(1, listed.Output!["count"]!.GetValue<int>());
        var popped = await fixture.RunAsync(stash, new { action = "pop", index = 0 });
        Assert.True(popped.Success, popped.Error);
        Assert.True(popped.Output!["completed"]!.GetValue<bool>());
        Assert.Contains("stash me", fixture.Read("README.md"));
        fixture.Write("README.md", "# drop me\n");
        Assert.True((await fixture.RunAsync(stash, new { action = "push" })).Success);
        var refusedDrop = await fixture.RunAsync(stash, new { action = "drop", index = 0 });
        Assert.False(refusedDrop.Success);
        Assert.Equal("confirmation_required", refusedDrop.ErrorCode);
        Assert.True((await fixture.RunAsync(stash, new { action = "drop", index = 0, confirm = true })).Success);
        Assert.True((await fixture.RunAsync(stash, new { action = "list" })).Output!["count"]!.GetValue<int>() == 0);
        fixture.Write("README.md", "# Test\n");

        var ignore = new VcsIgnoreManageCapability();
        var added = await fixture.RunAsync(ignore, new { action = "add", patterns = new[] { "node_modules/", ".env", "*.log" } });
        Assert.True(added.Success, added.Error);
        Assert.Equal(3, added.Output!["added"]!.AsArray().Count);
        Assert.True(added.Output!["verification"]!["verified"]!.GetValue<bool>());
        var checkedResult = await fixture.RunAsync(ignore, new { action = "check", paths = new[] { "node_modules/pkg/index.js", "src/app.cs", ".env" } });
        Assert.True(checkedResult.Success, checkedResult.Error);
        var results = checkedResult.Output!["results"]!.AsArray();
        Assert.True(results[0]!["ignored"]!.GetValue<bool>());
        Assert.False(results[1]!["ignored"]!.GetValue<bool>());
        Assert.True(results[2]!["ignored"]!.GetValue<bool>());
        var removed = await fixture.RunAsync(ignore, new { action = "remove", patterns = new[] { "*.log" } });
        Assert.True(removed.Success, removed.Error);
        Assert.Single(removed.Output!["removed"]!.AsArray());

        fixture.Write("tracked.txt", "for history\n");
        fixture.GitCli("add", "tracked.txt");
        fixture.GitCli("commit", "-m", "docs: add tracked file");
        var history = new VcsHistoryInspectCapability();
        var log = await fixture.RunAsync(history, new { action = "log", limit = 5 });
        Assert.True(log.Success, log.Error);
        Assert.True(log.Output!["count"]!.GetValue<int>() >= 2);
        var show = await fixture.RunAsync(history, new { action = "show", commit = "HEAD", include_patch = true });
        Assert.True(show.Success, show.Error);
        Assert.Equal("docs: add tracked file", show.Output!["commit"]!["subject"]!.GetValue<string>());
        Assert.Equal(1, show.Output["summary"]!["filesChanged"]!.GetValue<int>());
    }

    /// <summary>Remote management and fetch/pull/push are verified against a real bare repository.</summary>
    [Fact]
    public async Task Remote_sync_fetch_pull_push_with_bare_remote()
    {
        using var fixture = new GitFixture();
        var remote = Path.Combine(Path.GetTempPath(), "vcs-remote-" + Guid.NewGuid().ToString("N"));
        var clone = remote + "-clone";
        try
        {
            GitFixture.RunProcess("git", Path.GetTempPath(), "init", "--bare", "--initial-branch=main", remote);
            var remotes = new VcsRemoteManageCapability();
            var sync = new VcsSyncCapability();
            var added = await fixture.RunAsync(remotes, new { action = "add", name = "origin", url = remote });
            Assert.True(added.Success, added.Error);
            Assert.True(added.Output!["verification"]!["verified"]!.GetValue<bool>());

            var pushed = await fixture.RunAsync(sync, new { action = "push" });
            Assert.True(pushed.Success, pushed.Error);
            Assert.True(pushed.Output!["pushed"]!.GetValue<bool>());
            Assert.Equal("origin/main", pushed.Output["status"]!["upstream"]!.GetValue<string>());
            Assert.True(pushed.Output["verification"]!["remoteContainsHead"]!.GetValue<bool>());

            GitFixture.RunProcess("git", Path.GetTempPath(), "clone", remote, clone);
            GitFixture.RunProcess("git", clone, "config", "user.name", "Remote User");
            GitFixture.RunProcess("git", clone, "config", "user.email", "remote@example.com");
            File.WriteAllText(Path.Combine(clone, "remote.txt"), "from remote\n");
            GitFixture.RunProcess("git", clone, "add", "remote.txt");
            GitFixture.RunProcess("git", clone, "commit", "-m", "feat: remote change");
            GitFixture.RunProcess("git", clone, "push", "origin", "main");

            var fetched = await fixture.RunAsync(sync, new { action = "fetch" });
            Assert.True(fetched.Success, fetched.Error);
            Assert.Equal(1, fetched.Output!["status"]!["behind"]!.GetValue<int>());

            var pulled = await fixture.RunAsync(sync, new { action = "pull" });
            Assert.True(pulled.Success, pulled.Error);
            Assert.True(pulled.Output!["updated"]!.GetValue<bool>());
            Assert.True(File.Exists(Path.Combine(fixture.Root, "remote.txt")));

            var refusedForce = await fixture.RunAsync(sync, new { action = "push", force_with_lease = true });
            Assert.False(refusedForce.Success);
            Assert.Equal("confirmation_required", refusedForce.ErrorCode);

            var removedRefused = await fixture.RunAsync(remotes, new { action = "remove", name = "origin" });
            Assert.Equal("confirmation_required", removedRefused.ErrorCode);
        }
        finally
        {
            if (Directory.Exists(clone))
            {
                Directory.Delete(clone, true);
            }

            if (Directory.Exists(remote))
            {
                Directory.Delete(remote, true);
            }
        }
    }

    /// <summary>The core plugin registers all capabilities, skills and categories consistent with its manifest.</summary>
    [Fact]
    public void Plugin_registrations_match_manifest_and_are_complete()
    {
        var builder = new PluginBuilder();
        new VcsIntelligencePlugin().Configure(builder);
        Assert.Equal(17, builder.Capabilities.Count);
        Assert.Equal(28, builder.Skills.Count);
        Assert.Equal(2, builder.Categories.Count);
        Assert.Single(builder.ContextProviders);

        var root = FindRepoRoot();
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "aio.plugin.json")))!;
        var manifestCapabilities = manifest["contributions"]!["capabilities"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet();
        var registeredCapabilities = builder.Capabilities.Select(item => item.Descriptor.Id).ToHashSet();
        Assert.True(manifestCapabilities.SetEquals(registeredCapabilities), "Manifest capabilities do not match registered capabilities.");
        var manifestSkills = manifest["contributions"]!["skills"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet();
        var registeredSkills = builder.Skills.Select(item => item.Descriptor.Id).ToHashSet();
        Assert.True(manifestSkills.SetEquals(registeredSkills), "Manifest skills do not match registered skills.");
        var manifestPermissions = manifest["permissions"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet();
        Assert.Equal("aio.vcs-intelligence", manifest["id"]!.GetValue<string>());

        foreach (var registration in builder.Capabilities)
        {
            var descriptor = registration.Descriptor;
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Id));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Name));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Description));
            Assert.NotNull(descriptor.InputSchema);
            Assert.NotEmpty(descriptor.Tags);
            foreach (var permission in descriptor.Permissions)
            {
                Assert.Contains(permission.ToString(), manifestPermissions);
            }
        }

        foreach (var skill in builder.Skills)
        {
            Assert.True(skill.Descriptor.Instructions.Length > 100, $"Skill {skill.Descriptor.Id} content is too short.");
            Assert.False(string.IsNullOrWhiteSpace(skill.Descriptor.Description));
            Assert.NotEmpty(skill.Descriptor.Categories);
        }
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "aio.plugin.json")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the plugin repository root.");
    }
}

internal sealed class FakePluginContext : IPluginContext
{
    public FakePluginContext(string root)
    {
        Project = new FakeProject(root);
    }

    public string PluginId => "aio.vcs-intelligence";
    public IPluginStorage Storage => throw new NotSupportedException();
    public IPluginLogger Logger => throw new NotSupportedException();
    public IProjectContext Project { get; }
    public JsonElement Configuration => default;
    public IEventBus Events => throw new NotSupportedException();
    public bool HasPermission(AioPermission permission) => true;

    private sealed class FakeProject : IProjectContext
    {
        public FakeProject(string root)
        {
            RootPath = Path.GetFullPath(root);
            Name = "vcs-tests";
        }

        public string RootPath { get; }
        public string Name { get; }
        public string? ConfigPath => null;

        public string ResolvePath(string path)
        {
            var full = Path.GetFullPath(Path.Combine(RootPath, path));
            if (!full.Equals(RootPath, StringComparison.Ordinal) && !full.StartsWith(RootPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException($"Path '{path}' resolves outside the project root.");
            }

            return full;
        }

        public bool IsPathWithinProject(string path) => ResolvePath(path).Length > 0;
    }
}

internal sealed class FakeExecution : IExecutionContext
{
    public string ExecutionId => "exec-test";
    public string TaskId => "task-test";
    public string ParentExecutionId => string.Empty;
    public IProjectContext Project => Context.Project;
    public FakePluginContext Context { get; set; } = null!;
    public Dictionary<string, ICapability> Capabilities { get; } = new();
    public Dictionary<string, CapabilityResult> Results { get; } = new();

    public Task<CapabilityResult> InvokeAsync(string capabilityId, JsonElement? arguments, CancellationToken cancellationToken)
    {
        if (Results.TryGetValue(capabilityId, out var canned))
        {
            return Task.FromResult(canned);
        }

        if (Capabilities.TryGetValue(capabilityId, out var capability))
        {
            var invocation = new CapabilityInvocation
            {
                ExecutionId = "child-exec",
                CapabilityId = capabilityId,
                Arguments = arguments ?? AioJson.FromObject(new Dictionary<string, object?>()),
                Services = Context,
                Execution = this
            };
            return capability.ExecuteAsync(invocation, cancellationToken);
        }

        return Task.FromResult(CapabilityResult.Fail("Capability not available in the test execution context.", "capability_not_found"));
    }

    public void ReportProgress(double percent, string? message)
    {
    }

    public void SetValue(string key, JsonNode? value)
    {
    }

    public bool TryGetValue(string key, out JsonNode? value)
    {
        value = null;
        return false;
    }

    public IReadOnlyDictionary<string, JsonNode?> SnapshotValues() => new Dictionary<string, JsonNode?>();
}

internal sealed class GitFixture : IDisposable
{
    public GitFixture(bool initialCommit = true)
    {
        Root = Path.Combine(Path.GetTempPath(), "vcs-intelligence-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        GitCli("init", "-b", "main");
        GitCli("config", "user.name", "Test User");
        GitCli("config", "user.email", "test@example.com");
        if (initialCommit)
        {
            Write("README.md", "# Test\n");
            GitCli("add", "README.md");
            GitCli("commit", "-m", "feat: initial commit");
        }
    }

    public string Root { get; }
    public FakePluginContext Context => new(Root);

    public string Write(string relativePath, string content)
    {
        var fullPath = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        return fullPath;
    }

    public string Read(string relativePath) => File.ReadAllText(Path.Combine(Root, relativePath));

    public string GitCli(params string[] arguments) => RunProcess("git", Root, arguments);

    public async Task<CapabilityResult> RunAsync(ICapability capability, object? arguments = null, FakeExecution? execution = null)
    {
        var context = Context;
        var exec = execution ?? new FakeExecution { Context = context };
        var invocation = new CapabilityInvocation
        {
            ExecutionId = "exec-test",
            CapabilityId = capability.Describe().Id,
            Arguments = arguments is null ? AioJson.FromObject(new Dictionary<string, object?>()) : AioJson.FromObject(arguments),
            Services = context,
            Execution = exec
        };
        return await capability.ExecuteAsync(invocation, CancellationToken.None);
    }

    public static string RunProcess(string executable, string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{executable} {string.Join(" ", arguments)} failed ({process.ExitCode}): {stderr}");
        }

        return stdout.Trim();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, true);
            }
        }
        catch (IOException)
        {
        }
    }
}
