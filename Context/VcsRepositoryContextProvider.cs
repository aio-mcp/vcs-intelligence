using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Context;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Context;

/// <summary>
/// Contributes concise Git repository state to AIO-MCP project context so the coordinator and other plugins
/// can see the current branch, HEAD, upstream position, working-tree cleanliness, conflicts and remotes.
/// </summary>
public sealed class VcsRepositoryContextProvider : IContextProvider
{
    /// <summary>The context provider identifier.</summary>
    public const string ProviderId = "vcs.repository.context";

    private readonly GitRunner _git;

    /// <summary>Creates the provider using the default Git executable.</summary>
    public VcsRepositoryContextProvider() : this(new GitRunner())
    {
    }

    internal VcsRepositoryContextProvider(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the repository context contribution.</summary>
    public ContextProviderDescriptor Describe() => new()
    {
        Id = ProviderId,
        Name = "VCS Repository Context",
        Description = "Supplies current Git branch, HEAD, upstream tracking position, working-tree change counts, conflicts, in-progress operations and remotes.",
        Categories = ["vcs", "git", "context"],
        DependsOn = [],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.ProcessExecution],
        Version = "1.0.0"
    };

    /// <summary>Reads lightweight repository state for the project context snapshot.</summary>
    public async Task<JsonNode?> ProvideAsync(ProjectContextRequest request, IPluginContext services, CancellationToken cancellationToken)
    {
        var (repository, failure) = await GitRepositoryResolver.ResolveAsync(services, _git, cancellationToken).ConfigureAwait(false);
        if (failure is not null || repository is null)
        {
            return new JsonObject { ["type"] = "none" };
        }

        var statusRead = await GitStatusService.ReadAsync(_git, repository, cancellationToken).ConfigureAwait(false);
        if (statusRead.Snapshot is null)
        {
            return new JsonObject { ["type"] = "git", ["root"] = repository.Root, ["statusAvailable"] = false };
        }

        var status = statusRead.Snapshot;
        var remotesOutcome = await _git.RunAsync(repository.Root, ["remote", "-v"], cancellationToken: cancellationToken).ConfigureAwait(false);
        var remotes = new List<object>();
        if (remotesOutcome.Succeeded)
        {
            var map = new Dictionary<string, (string? Fetch, string? Push)>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var line in GitRunner.Lines(remotesOutcome.StandardOutput))
            {
                var tab = line.IndexOf('\t');
                if (tab <= 0)
                {
                    continue;
                }

                var name = line[..tab];
                var rest = line[(tab + 1)..];
                if (!map.TryGetValue(name, out var entry))
                {
                    entry = (null, null);
                    order.Add(name);
                }

                if (rest.EndsWith(" (fetch)", StringComparison.Ordinal))
                {
                    entry.Fetch = rest[..^" (fetch)".Length];
                }
                else if (rest.EndsWith(" (push)", StringComparison.Ordinal))
                {
                    entry.Push = rest[..^" (push)".Length];
                }

                map[name] = entry;
            }

            remotes.AddRange(order.Select(name => (object)new { name, fetchUrl = map[name].Fetch, pushUrl = map[name].Push }));
        }

        return JsonOutput.From(new
        {
            type = "git",
            root = repository.Root,
            branch = status.Branch,
            detached = status.Detached,
            head = status.HeadCommit,
            upstream = status.Upstream,
            ahead = status.Ahead,
            behind = status.Behind,
            clean = status.Clean,
            staged = status.Staged.Count,
            unstaged = status.Unstaged.Count,
            untracked = status.Untracked.Count,
            conflicts = status.Conflicted.Count,
            operationsInProgress = status.OperationsInProgress,
            remotes
        });
    }
}
