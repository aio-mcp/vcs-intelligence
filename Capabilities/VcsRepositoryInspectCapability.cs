using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Discovers the Git repository containing the AIO project and returns structured facts used by
/// planning and other capabilities: current branch and commit, remotes, configuration, operation
/// state and commit-message conventions inferred from recent history and configuration files.
/// </summary>
public sealed partial class VcsRepositoryInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.repository.inspect";

    private static readonly string[] ConventionConfigFiles =
    [
        ".commitlintrc",
        ".commitlintrc.json",
        ".commitlintrc.yml",
        ".commitlintrc.yaml",
        ".commitlintrc.js",
        ".commitlintrc.cjs",
        "commitlint.config.js",
        "commitlint.config.cjs",
        "commitlint.config.mjs",
        "commitlint.config.ts",
        ".gitmessage",
        ".github/pull_request_template.md",
        ".github/PULL_REQUEST_TEMPLATE.md",
        "CONTRIBUTING.md"
    ];

    private static readonly HashSet<string> SelectedConfigKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "user.name", "user.email", "commit.gpgsign", "pull.rebase", "fetch.prune",
        "core.autocrlf", "init.defaultBranch", "commit.template", "core.hooksPath"
    };

    [GeneratedRegex("^(?<type>[a-z]+)(?:\\((?<scope>[^()\\r\\n]+)\\))?(?<breaking>!)?: .+$", RegexOptions.CultureInvariant)]
    private static partial Regex ConventionalRegex();

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsRepositoryInspectCapability() : this(new GitRunner())
    {
    }

    internal VcsRepositoryInspectCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the repository inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect Git Repository",
        Description =
            "Discovers the Git repository for the project and returns current branch and commit, remotes, relevant " +
            "configuration, in-progress operations, and inferred commit-message conventions from recent history and config files.",
        Tags = ["vcs", "git", "repository", "inspect", "read", "conventions", "context"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["repository-info"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.ProcessExecution],
        Skills = ["vcs-git-fundamentals", "vcs-commit-messages", "vcs-repository-hygiene"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {},
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Inspects the repository containing the project root.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        var (repository, failure) = await GitRepositoryResolver.ResolveAsync(invocation.Services, _git, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var repo = repository!;
        var statusRead = await GitStatusService.ReadAsync(_git, repo, cancellationToken).ConfigureAwait(false);
        if (statusRead.Snapshot is null)
        {
            return CapabilityResult.Fail($"Could not read repository status: {statusRead.Error}", "git_status_failed");
        }

        var status = statusRead.Snapshot;
        var warnings = new List<string>();

        var remotesTask = _git.RunAsync(repo.Root, ["remote", "-v"], cancellationToken: cancellationToken);
        var configTask = _git.RunAsync(repo.Root, ["config", "--list", "--null"], cancellationToken: cancellationToken);
        var branchesTask = _git.RunAsync(repo.Root, ["for-each-ref", "--format=%(refname:short)", "refs/heads"], cancellationToken: cancellationToken);
        var shallowTask = _git.RunAsync(repo.Root, ["rev-parse", "--is-shallow-repository"], cancellationToken: cancellationToken);
        Task<ProcessOutcome>? logTask = status.HeadCommit is null
            ? null
            : _git.RunAsync(repo.Root, ["log", "-1", "--format=%H%x1f%h%x1f%s%x1f%an%x1f%ae%x1f%aI"], cancellationToken: cancellationToken);
        Task<ProcessOutcome>? subjectsTask = status.HeadCommit is null
            ? null
            : _git.RunAsync(repo.Root, ["log", "-30", "--format=%s"], cancellationToken: cancellationToken);

        var awaitedTasks = new List<Task> { remotesTask, configTask, branchesTask, shallowTask };
        if (logTask is not null && subjectsTask is not null)
        {
            awaitedTasks.Add(logTask);
            awaitedTasks.Add(subjectsTask);
        }

        await Task.WhenAll(awaitedTasks).ConfigureAwait(false);

        var remotes = ParseRemotes(remotesTask.Result);
        var config = ParseConfig(configTask.Result);
        var localBranches = GitRunner.Lines(branchesTask.Result.StandardOutput);
        var shallow = shallowTask.Result.Succeeded &&
                      shallowTask.Result.StandardOutput.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);

        object? current = null;
        var logOutcome = logTask is null ? null : await logTask.ConfigureAwait(false);
        if (logOutcome is { Succeeded: true })
        {
            var fields = logOutcome.StandardOutput.Trim().Split('\x1f');
            if (fields.Length >= 6)
            {
                current = new
                {
                    branch = status.Branch,
                    detached = status.Detached,
                    commit = fields[0],
                    shortCommit = fields[1],
                    subject = fields[2],
                    author = new { name = fields[3], email = fields[4], date = fields[5] },
                    upstream = status.Upstream,
                    ahead = status.Ahead,
                    behind = status.Behind
                };
            }
        }

        if (current is null)
        {
            current = new
            {
                branch = status.Branch,
                detached = status.Detached,
                commit = status.HeadCommit,
                upstream = status.Upstream,
                ahead = status.Ahead,
                behind = status.Behind
            };
        }

        var subjectsOutcome = subjectsTask is null ? null : await subjectsTask.ConfigureAwait(false);
        var subjects = subjectsOutcome is { Succeeded: true }
            ? GitRunner.Lines(subjectsOutcome.StandardOutput)
            : [];
        var conventionalCount = 0;
        var conventionalSamples = 0;
        foreach (var subject in subjects)
        {
            if (subject.StartsWith("Merge ", StringComparison.Ordinal) ||
                subject.StartsWith("Revert \"", StringComparison.Ordinal) ||
                subject.StartsWith("fixup! ", StringComparison.Ordinal) ||
                subject.StartsWith("squash! ", StringComparison.Ordinal))
            {
                continue;
            }

            conventionalSamples++;
            var match = ConventionalRegex().Match(subject);
            if (match.Success && CommitMessageValidator.ConventionalTypes.Contains(match.Groups["type"].Value))
            {
                conventionalCount++;
            }
        }

        var ratio = conventionalSamples == 0 ? (double?)null : Math.Round((double)conventionalCount / conventionalSamples, 2);
        var style = conventionalSamples == 0
            ? "unknown"
            : conventionalCount > 0 && conventionalCount >= conventionalSamples * 0.6 ? "conventional" : "plain";
        var configFiles = ConventionConfigFiles.Where(file => File.Exists(RepoPath.Combine(repo.Root, file))).ToList();

        var defaultBranch = localBranches.Contains("main", StringComparer.Ordinal)
            ? "main"
            : localBranches.Contains("master", StringComparer.Ordinal)
                ? "master"
                : config.TryGetValue("init.defaultBranch", out var initialDefault) && !string.IsNullOrWhiteSpace(initialDefault)
                    ? initialDefault
                    : localBranches.Contains(status.Branch ?? string.Empty, StringComparer.Ordinal) ? status.Branch : null;

        if (localBranches.Count == 0)
        {
            warnings.Add("The repository has no commits or local branches yet. Create the initial commit on an appropriate branch.");
        }

        var payload = new
        {
            repository = new
            {
                root = repo.Root,
                projectRoot = repo.ProjectRoot,
                gitDir = repo.GitDir,
                shallow
            },
            current,
            remotes,
            operationsInProgress = status.OperationsInProgress,
            configuration = new
            {
                userName = GetConfig(config, "user.name"),
                userEmail = GetConfig(config, "user.email"),
                commitGpgsign = GetConfig(config, "commit.gpgsign"),
                pullRebase = GetConfig(config, "pull.rebase"),
                fetchPrune = GetConfig(config, "fetch.prune"),
                coreAutocrlf = GetConfig(config, "core.autocrlf"),
                commitTemplate = GetConfig(config, "commit.template"),
                hooksPath = GetConfig(config, "core.hooksPath")
            },
            conventions = new
            {
                defaultBranch,
                localBranches,
                commitMessage = new
                {
                    style,
                    conventionalRatio = ratio,
                    sampleSize = conventionalSamples,
                    recentSubjects = subjects.Take(10).ToList(),
                    configFiles,
                    guidance = style == "conventional"
                        ? "Recent history follows Conventional Commits; prefer a validated '<type>(<scope>): <summary>' subject."
                        : style == "plain"
                            ? "Recent history uses plain subjects; keep a concise imperative subject and explain the why in the body."
                            : "No commit history yet; follow the repository's contributing documentation or Conventional Commits."
                }
            },
            warnings
        };

        return JsonOutput.Ok(payload, warnings);
    }

    private static List<object> ParseRemotes(ProcessOutcome outcome)
    {
        var remotes = new Dictionary<string, (string? Fetch, string? Push)>(StringComparer.Ordinal);
        var order = new List<string>();
        if (!outcome.Succeeded)
        {
            return [];
        }

        foreach (var line in GitRunner.Lines(outcome.StandardOutput))
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0)
            {
                continue;
            }

            var name = line[..tab];
            var rest = line[(tab + 1)..];
            var fetchMarker = " (fetch)";
            var pushMarker = " (push)";
            if (!remotes.TryGetValue(name, out var entry))
            {
                entry = (null, null);
                order.Add(name);
            }

            if (rest.EndsWith(fetchMarker, StringComparison.Ordinal))
            {
                entry.Fetch = rest[..^fetchMarker.Length];
            }
            else if (rest.EndsWith(pushMarker, StringComparison.Ordinal))
            {
                entry.Push = rest[..^pushMarker.Length];
            }

            remotes[name] = entry;
        }

        return order.Select(name => (object)new
        {
            name,
            fetchUrl = remotes[name].Fetch,
            pushUrl = remotes[name].Push
        }).ToList();
    }

    private static Dictionary<string, string> ParseConfig(ProcessOutcome outcome)
    {
        var config = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!outcome.Succeeded)
        {
            return config;
        }

        foreach (var token in GitRunner.SplitNul(outcome.StandardOutput))
        {
            var newline = token.IndexOf('\n');
            if (newline <= 0)
            {
                continue;
            }

            var key = token[..newline];
            if (SelectedConfigKeys.Contains(key) && !config.ContainsKey(key))
            {
                config[key] = token[(newline + 1)..];
            }
        }

        return config;
    }

    private static string? GetConfig(Dictionary<string, string> config, string key) =>
        config.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
}
