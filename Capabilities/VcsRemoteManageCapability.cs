using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Manages local Git remote configuration: list remotes and their fetch/push URLs, add, rename,
/// change URLs or remove a remote (removal requires explicit confirmation). Does not contact remotes.
/// </summary>
public sealed class VcsRemoteManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.remote.manage";

    private static readonly string[] Actions = ["list", "add", "remove", "rename", "set-url"];

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsRemoteManageCapability() : this(new GitRunner())
    {
    }

    internal VcsRemoteManageCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the remote management capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage Git Remotes",
        Description =
            "Lists configured Git remotes or adds, renames, updates or removes remote configuration. " +
            "Removal requires confirm=true. Remote commands that contact the server are provided by vcs.sync.",
        Tags = ["vcs", "git", "remote", "origin", "configuration", "manage", "write"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["remotes"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.ProcessExecution],
        Skills = ["vcs-git-fundamentals", "vcs-repository-hygiene", "vcs-procedure-sync-remote"],
        Requires = [VcsRepositoryInspectCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": {
                  "type": "string",
                  "enum": ["list", "add", "remove", "rename", "set-url"],
                  "description": "Remote operation to perform."
                },
                "name": { "type": "string", "description": "Remote name for add/remove/rename/set-url." },
                "url": { "type": "string", "description": "Remote URL for add or set-url." },
                "new_name": { "type": "string", "description": "New remote name for rename." },
                "push": { "type": "boolean", "description": "For set-url: update only the push URL. Defaults to false (fetch URL)." },
                "confirm": { "type": "boolean", "description": "Explicit user approval for remove. Defaults to false." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested remote operation.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        string? name;
        string? url;
        string? newName;
        bool push;
        bool confirm;
        try
        {
            var rawAction = CapabilityArguments.GetRequiredString(invocation.Arguments, "action");
            action = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            name = CapabilityArguments.GetOptionalString(invocation.Arguments, "name")?.Trim();
            url = CapabilityArguments.GetOptionalString(invocation.Arguments, "url")?.Trim();
            newName = CapabilityArguments.GetOptionalString(invocation.Arguments, "new_name")?.Trim();
            push = CapabilityArguments.GetOptionalBool(invocation.Arguments, "push", false);
            confirm = CapabilityArguments.GetOptionalBool(invocation.Arguments, "confirm", false);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var (repository, failure) = await GitRepositoryResolver.ResolveAsync(invocation.Services, _git, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var repo = repository!;
        if (action == "list")
        {
            return await ListAsync(repo, cancellationToken).ConfigureAwait(false);
        }

        var nameError = GitRefValidator.ValidateRemoteName(name, "name");
        if (nameError is not null)
        {
            return CapabilityResult.Fail(nameError, "invalid_arguments");
        }

        return action switch
        {
            "add" => await AddAsync(repo, name!, url, cancellationToken).ConfigureAwait(false),
            "remove" => await RemoveAsync(repo, name!, confirm, cancellationToken).ConfigureAwait(false),
            "rename" => await RenameAsync(repo, name!, newName, cancellationToken).ConfigureAwait(false),
            "set-url" => await SetUrlAsync(repo, name!, url, push, cancellationToken).ConfigureAwait(false),
            _ => CapabilityResult.Fail($"Unsupported remote action '{action}'.", "invalid_arguments")
        };
    }

    private async Task<CapabilityResult> ListAsync(GitRepository repo, CancellationToken cancellationToken)
    {
        var (remotes, error) = await ReadRemotesAsync(repo, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return CapabilityResult.Fail(error, "remote_list_failed");
        }

        return JsonOutput.Ok(new { action = "list", remotes });
    }

    private async Task<CapabilityResult> AddAsync(GitRepository repo, string name, string? url, CancellationToken cancellationToken)
    {
        var urlError = GitRefValidator.ValidateRemoteUrl(url, "url");
        if (urlError is not null)
        {
            return CapabilityResult.Fail(urlError, "invalid_arguments");
        }

        var before = await ReadRemotesAsync(repo, cancellationToken).ConfigureAwait(false);
        if (before.Remotes.Any(remote => string.Equals(remote.Name, name, StringComparison.Ordinal)))
        {
            return CapabilityResult.Fail($"Remote '{name}' already exists. Use set-url to change its URL.", "remote_exists");
        }

        var outcome = await _git.RunAsync(repo.Root, ["remote", "add", name, url!], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "remote_add_failed");
        }

        var after = await ReadRemotesAsync(repo, cancellationToken).ConfigureAwait(false);
        var remote = after.Remotes.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
        return JsonOutput.Ok(new
        {
            action = "add",
            remote,
            remotes = after.Remotes,
            verification = new { exists = remote is not null, fetchUrlMatches = remote?.FetchUrl == url, verified = remote?.FetchUrl == url }
        });
    }

    private async Task<CapabilityResult> RemoveAsync(GitRepository repo, string name, bool confirm, CancellationToken cancellationToken)
    {
        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Removing a remote changes local tracking configuration and cannot be undone automatically. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var before = await ReadRemotesAsync(repo, cancellationToken).ConfigureAwait(false);
        if (!before.Remotes.Any(remote => string.Equals(remote.Name, name, StringComparison.Ordinal)))
        {
            return CapabilityResult.Fail($"Remote '{name}' does not exist.", "remote_not_found");
        }

        var outcome = await _git.RunAsync(repo.Root, ["remote", "remove", name], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "remote_remove_failed");
        }

        var after = await ReadRemotesAsync(repo, cancellationToken).ConfigureAwait(false);
        var removed = after.Remotes.All(remote => !string.Equals(remote.Name, name, StringComparison.Ordinal));
        return JsonOutput.Ok(new
        {
            action = "remove",
            removedRemote = name,
            remotes = after.Remotes,
            verification = new { removed, verified = removed }
        });
    }

    private async Task<CapabilityResult> RenameAsync(GitRepository repo, string name, string? newName, CancellationToken cancellationToken)
    {
        var newNameError = GitRefValidator.ValidateRemoteName(newName, "new_name");
        if (newNameError is not null)
        {
            return CapabilityResult.Fail(newNameError, "invalid_arguments");
        }

        if (string.Equals(name, newName, StringComparison.Ordinal))
        {
            return CapabilityResult.Fail("Argument 'new_name' must differ from 'name'.", "invalid_arguments");
        }

        var outcome = await _git.RunAsync(repo.Root, ["remote", "rename", name, newName!], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "remote_rename_failed");
        }

        var after = await ReadRemotesAsync(repo, cancellationToken).ConfigureAwait(false);
        var renamed = after.Remotes.Any(remote => string.Equals(remote.Name, newName, StringComparison.Ordinal));
        return JsonOutput.Ok(new
        {
            action = "rename",
            previousName = name,
            name = newName,
            remotes = after.Remotes,
            verification = new { renamed, verified = renamed }
        });
    }

    private async Task<CapabilityResult> SetUrlAsync(GitRepository repo, string name, string? url, bool push, CancellationToken cancellationToken)
    {
        var urlError = GitRefValidator.ValidateRemoteUrl(url, "url");
        if (urlError is not null)
        {
            return CapabilityResult.Fail(urlError, "invalid_arguments");
        }

        var args = new List<string> { "remote", "set-url" };
        if (push)
        {
            args.Add("--push");
        }

        args.Add(name);
        args.Add(url!);
        var outcome = await _git.RunAsync(repo.Root, args, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "remote_set_url_failed");
        }

        var after = await ReadRemotesAsync(repo, cancellationToken).ConfigureAwait(false);
        var remote = after.Remotes.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
        var actual = push ? remote?.PushUrl : remote?.FetchUrl;
        return JsonOutput.Ok(new
        {
            action = "set-url",
            remote,
            pushedUrlOnly = push,
            remotes = after.Remotes,
            verification = new { matches = actual == url, actualUrl = actual, verified = actual == url }
        });
    }

    private async Task<(IReadOnlyList<RemoteInfo> Remotes, string? Error)> ReadRemotesAsync(GitRepository repo, CancellationToken cancellationToken)
    {
        var outcome = await _git.RunAsync(repo.Root, ["remote", "-v"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Started)
        {
            return ([], $"Git is not available: {outcome.StartError}. Install Git and ensure it is on PATH.");
        }

        if (!outcome.Succeeded)
        {
            return ([], GitRunner.DescribeFailure(outcome));
        }

        var entries = new Dictionary<string, (string? FetchUrl, string? PushUrl)>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var line in GitRunner.Lines(outcome.StandardOutput))
        {
            var tab = line.IndexOf('\t');
            if (tab <= 0)
            {
                continue;
            }

            var name = line[..tab];
            var rest = line[(tab + 1)..];
            if (!entries.TryGetValue(name, out var entry))
            {
                entry = (null, null);
                order.Add(name);
            }

            if (rest.EndsWith(" (fetch)", StringComparison.Ordinal))
            {
                entry.FetchUrl = rest[..^" (fetch)".Length];
            }
            else if (rest.EndsWith(" (push)", StringComparison.Ordinal))
            {
                entry.PushUrl = rest[..^" (push)".Length];
            }

            entries[name] = entry;
        }

        return (order.Select(name => new RemoteInfo(name, entries[name].FetchUrl, entries[name].PushUrl)).ToList(), null);
    }

    private sealed record RemoteInfo(string Name, string? FetchUrl, string? PushUrl);
}
