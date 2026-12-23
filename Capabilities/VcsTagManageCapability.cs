using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Manages local Git tags: lists lightweight and annotated tags with their targets, creates
/// lightweight, annotated or signed tags with validation, and deletes tags only with explicit confirmation.
/// Pushing tags is performed by vcs.sync action=push with follow_tags=true.
/// </summary>
public sealed class VcsTagManageCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.tag.manage";

    private static readonly string[] Actions = ["list", "create", "delete"];

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsTagManageCapability() : this(new GitRunner())
    {
    }

    internal VcsTagManageCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the tag management capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Manage Git Tags",
        Description =
            "Lists tags (lightweight and annotated with targets and dates), creates a validated lightweight, annotated or signed tag, " +
            "or deletes a local tag (requires confirm=true). Returns post-operation verification.",
        Tags = ["vcs", "git", "tag", "version", "release", "write"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["tags"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.GitWrite, AioPermission.ProcessExecution],
        Skills = ["vcs-version-tagging", "vcs-release-management", "vcs-procedure-prepare-release"],
        Requires = [VcsHistoryInspectCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "required": ["action"],
              "properties": {
                "action": { "type": "string", "enum": ["list", "create", "delete"], "description": "Tag operation." },
                "name": { "type": "string", "description": "Tag name for create/delete." },
                "target": { "type": "string", "description": "Commit or revision to tag. Defaults to HEAD." },
                "message": { "type": "string", "description": "Annotation message for annotated or signed tags." },
                "sign": { "type": "boolean", "description": "Create a GPG-signed annotated tag (-s). Requires message and a configured signing key. Defaults to false." },
                "confirm": { "type": "boolean", "description": "Explicit user approval required for delete. Defaults to false." }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Executes the requested tag operation.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        string action;
        string? name;
        string? target;
        string? message;
        bool sign;
        bool confirm;
        try
        {
            var rawAction = CapabilityArguments.GetRequiredString(invocation.Arguments, "action");
            action = CapabilityArguments.GetOptionalEnum(invocation.Arguments, "action", rawAction, Actions);
            name = CapabilityArguments.GetOptionalString(invocation.Arguments, "name")?.Trim();
            target = CapabilityArguments.GetOptionalString(invocation.Arguments, "target")?.Trim();
            message = CapabilityArguments.GetOptionalString(invocation.Arguments, "message");
            sign = CapabilityArguments.GetOptionalBool(invocation.Arguments, "sign", false);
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
        return action switch
        {
            "list" => await ListAsync(repo, cancellationToken).ConfigureAwait(false),
            "create" => await CreateAsync(repo, name, target, message, sign, cancellationToken).ConfigureAwait(false),
            "delete" => await DeleteAsync(repo, name, confirm, cancellationToken).ConfigureAwait(false),
            _ => CapabilityResult.Fail($"Unsupported tag action '{action}'.", "invalid_arguments")
        };
    }

    private async Task<CapabilityResult> ListAsync(GitRepository repo, CancellationToken cancellationToken)
    {
        var outcome = await _git.RunAsync(repo.Root, TagListArguments(), cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "tag_list_failed");
        }

        var tags = ParseTags(outcome.StandardOutput);
        return JsonOutput.Ok(new { action = "list", count = tags.Count, tags });
    }

    private async Task<CapabilityResult> CreateAsync(
        GitRepository repo,
        string? name,
        string? target,
        string? message,
        bool sign,
        CancellationToken cancellationToken)
    {
        var nameError = GitRefValidator.ValidateBranchOrTagName(name, "name");
        if (nameError is not null)
        {
            return CapabilityResult.Fail(nameError, "invalid_arguments");
        }

        if (!string.IsNullOrWhiteSpace(target))
        {
            var targetError = GitRefValidator.ValidateRevision(target, "target");
            if (targetError is not null)
            {
                return CapabilityResult.Fail(targetError, "invalid_arguments");
            }
        }

        if (sign && string.IsNullOrWhiteSpace(message))
        {
            return CapabilityResult.Fail("Argument 'message' is required when sign=true so the signed tag has an annotation.", "invalid_arguments");
        }

        var exists = await _git.RunAsync(repo.Root, ["show-ref", "--verify", "--quiet", $"refs/tags/{name}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!exists.Started)
        {
            return GitErrors.GitUnavailable(exists);
        }

        if (exists.Succeeded)
        {
            return CapabilityResult.Fail($"Tag '{name}' already exists. Delete it or choose a new version.", "tag_exists");
        }

        var args = new List<string> { "tag" };
        if (sign)
        {
            args.Add("-s");
        }
        else if (!string.IsNullOrWhiteSpace(message))
        {
            args.Add("-a");
        }

        args.Add(name!);
        if (!string.IsNullOrWhiteSpace(message))
        {
            args.Add("-m");
            args.Add(message);
        }

        if (!string.IsNullOrWhiteSpace(target))
        {
            args.Add(target);
        }

        var outcome = await _git.RunAsync(repo.Root, args, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "tag_create_failed");
        }

        var listOutcome = await _git.RunAsync(repo.Root, TagListArguments(name!), cancellationToken: cancellationToken).ConfigureAwait(false);
        var tags = listOutcome.Succeeded ? ParseTags(listOutcome.StandardOutput) : [];
        var created = tags.FirstOrDefault();
        return JsonOutput.Ok(new
        {
            action = "create",
            tag = created,
            tagName = name,
            type = !string.IsNullOrWhiteSpace(message) ? (sign ? "signed" : "annotated") : "lightweight",
            verification = new
            {
                exists = created is not null,
                target = created?.Target,
                resolved = created?.Target is not null,
                verified = created is not null && !string.IsNullOrWhiteSpace(created!.Target)
            }
        });
    }

    private async Task<CapabilityResult> DeleteAsync(GitRepository repo, string? name, bool confirm, CancellationToken cancellationToken)
    {
        var nameError = GitRefValidator.ValidateBranchOrTagName(name, "name");
        if (nameError is not null)
        {
            return CapabilityResult.Fail(nameError, "invalid_arguments");
        }

        if (!confirm)
        {
            return CapabilityResult.Fail(
                "Deleting a tag can break release traceability and other clones that reference it. Obtain explicit user approval and call again with confirm=true.",
                "confirmation_required");
        }

        var exists = await _git.RunAsync(repo.Root, ["show-ref", "--verify", "--quiet", $"refs/tags/{name}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!exists.Started)
        {
            return GitErrors.GitUnavailable(exists);
        }

        if (!exists.Succeeded)
        {
            return CapabilityResult.Fail($"Tag '{name}' does not exist.", "tag_not_found");
        }

        var outcome = await _git.RunAsync(repo.Root, ["tag", "-d", name!], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            return GitErrors.CommandFailed(outcome, "tag_delete_failed");
        }

        var verify = await _git.RunAsync(repo.Root, ["show-ref", "--verify", "--quiet", $"refs/tags/{name}"], cancellationToken: cancellationToken).ConfigureAwait(false);
        var deleted = !verify.Succeeded;
        return JsonOutput.Ok(new
        {
            action = "delete",
            deletedTag = name,
            verification = new { deleted, verified = deleted }
        });
    }

    private static string[] TagListArguments(string? pattern = null)
    {
        var args = new List<string>
        {
            "for-each-ref",
            "--sort=-creatordate",
            "--format=%(refname:short)%00%(objecttype)%00%(objectname:short)%00%(*objectname:short)%00%(creatordate:iso-strict)%00%(contents:subject)%00%(taggername)%00%(subject)",
            "refs/tags"
        };
        if (!string.IsNullOrWhiteSpace(pattern))
        {
            args.Add($"refs/tags/{pattern}");
        }

        return args.ToArray();
    }

    private static List<TagInfo> ParseTags(string output)
    {
        var tags = new List<TagInfo>();
        foreach (var line in GitRunner.Lines(output))
        {
            var fields = line.Split('\0');
            if (fields.Length < 8 || string.IsNullOrWhiteSpace(fields[0]))
            {
                continue;
            }

            var annotated = fields[1] == "tag";
            tags.Add(new TagInfo(
                fields[0],
                annotated ? "annotated" : "lightweight",
                NullIfEmpty(fields[3]) ?? NullIfEmpty(fields[2]),
                annotated ? NullIfEmpty(fields[2]) : null,
                NullIfEmpty(fields[4]),
                NullIfEmpty(fields[5]) ?? NullIfEmpty(fields[7]),
                NullIfEmpty(fields[6])));
        }

        return tags;
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private sealed record TagInfo(
        string Name,
        string Type,
        string? Target,
        string? TagObject,
        string? Date,
        string? Subject,
        string? Tagger);
}
