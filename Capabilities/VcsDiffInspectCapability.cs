using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

internal sealed record DiffArguments(
    string Scope,
    string? BaseRef,
    string? CommitRef,
    string? FromRef,
    string? ToRef,
    IReadOnlyList<string> RawPaths,
    int ContextLines,
    bool IncludePatch,
    int MaxPatchChars);

internal static class DiffArgumentSupport
{
    public const string DiffScopesText = "working, staged, unstaged, branch, commit, range";

    public static bool TryParse(
        JsonElement arguments,
        bool defaultIncludePatch,
        int defaultMaxPatchChars,
        out DiffArguments parsed,
        out string? error)
    {
        try
        {
            var scope = CapabilityArguments.GetOptionalEnum(
                arguments,
                "scope",
                "working",
                "working",
                "staged",
                "unstaged",
                "branch",
                "commit",
                "range");
            parsed = new DiffArguments(
                scope,
                CapabilityArguments.GetOptionalString(arguments, "base")?.Trim(),
                CapabilityArguments.GetOptionalString(arguments, "commit")?.Trim(),
                CapabilityArguments.GetOptionalString(arguments, "from")?.Trim(),
                CapabilityArguments.GetOptionalString(arguments, "to")?.Trim(),
                CapabilityArguments.GetOptionalStringList(arguments, "paths"),
                CapabilityArguments.GetOptionalInt(arguments, "context_lines", 3, 0, 20),
                CapabilityArguments.GetOptionalBool(arguments, "include_patch", defaultIncludePatch),
                CapabilityArguments.GetOptionalInt(arguments, "max_patch_chars", defaultMaxPatchChars, 1_000, 500_000));
            error = null;
            return true;
        }
        catch (ArgumentException ex)
        {
            parsed = null!;
            error = ex.Message;
            return false;
        }
    }

    public static DiffQuery BuildQuery(string repoRoot, DiffArguments arguments)
    {
        IReadOnlyList<string> paths = arguments.RawPaths.Count == 0
            ? []
            : RepoPath.ResolveRepositoryPaths(repoRoot, arguments.RawPaths, "paths");

        return new DiffQuery(
            arguments.Scope,
            arguments.BaseRef,
            arguments.CommitRef,
            arguments.FromRef,
            arguments.ToRef,
            paths,
            arguments.ContextLines,
            arguments.IncludePatch,
            arguments.MaxPatchChars);
    }

    public static CapabilityResult ToFailure(DiffCollectionResult result) =>
        result.Details is null
            ? CapabilityResult.Fail(result.Error ?? "Diff inspection failed.", result.ErrorCode ?? "diff_failed")
            : new CapabilityResult
            {
                Success = false,
                Error = result.Error ?? "Diff inspection failed.",
                ErrorCode = result.ErrorCode ?? "diff_failed",
                Output = Infrastructure.JsonOutput.From(result.Details)
            };
}

/// <summary>
/// Inspects differences across working tree, index, branch, commit and revision-range scopes.
/// Returns structured changed-file metadata, additions/deletions and an optional bounded patch.
/// </summary>
public sealed class VcsDiffInspectCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.diff.inspect";

    private readonly Infrastructure.GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsDiffInspectCapability() : this(new Infrastructure.GitRunner())
    {
    }

    internal VcsDiffInspectCapability(Infrastructure.GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the diff inspection capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Inspect Git Diff",
        Description =
            "Returns changed files with status, additions and deletions plus an optional size-limited unified patch. " +
            "Supports working tree (all uncommitted changes vs HEAD), staged, unstaged, branch (base...HEAD), commit (vs first parent) and revision range scopes.",
        Tags = ["vcs", "git", "diff", "changes", "patch", "inspect", "read", "review"],
        Categories = ["vcs", "git", "software.version-control"],
        Inputs = ["project"],
        Outputs = ["diff"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.ProcessExecution],
        Skills = ["vcs-review-changes", "vcs-code-review", "vcs-atomic-commits"],
        Requires = [VcsStatusCapability.CapabilityId],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {
                "scope": {
                  "type": "string",
                  "enum": ["working", "staged", "unstaged", "branch", "commit", "range"],
                  "description": "Diff scope. working = all uncommitted changes vs HEAD (default); staged = index vs HEAD; unstaged = working tree vs index; branch = base...HEAD; commit = commit vs first parent; range = from..to."
                },
                "base": { "type": "string", "description": "Base revision for scope=branch." },
                "commit": { "type": "string", "description": "Commit revision for scope=commit." },
                "from": { "type": "string", "description": "Start revision for scope=range." },
                "to": { "type": "string", "description": "End revision for scope=range." },
                "paths": {
                  "oneOf": [
                    { "type": "string" },
                    { "type": "array", "items": { "type": "string" } }
                  ],
                  "description": "Optional repository-relative path or pathspec filter."
                },
                "context_lines": {
                  "type": "integer",
                  "minimum": 0,
                  "maximum": 20,
                  "description": "Unified diff context lines. Defaults to 3."
                },
                "include_patch": {
                  "type": "boolean",
                  "description": "Include unified patch text. Defaults to true."
                },
                "max_patch_chars": {
                  "type": "integer",
                  "minimum": 1000,
                  "maximum": 500000,
                  "description": "Maximum patch characters returned before truncation. Defaults to 100000."
                }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Inspects the requested diff scope.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        if (!DiffArgumentSupport.TryParse(invocation.Arguments, true, 100_000, out var arguments, out var argumentError))
        {
            return CapabilityResult.Fail(argumentError!, "invalid_arguments");
        }

        var (repository, failure) = await GitRepositoryResolver.ResolveAsync(invocation.Services, _git, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var repo = repository!;
        DiffQuery query;
        try
        {
            query = DiffArgumentSupport.BuildQuery(repo.Root, arguments);
        }
        catch (ArgumentException ex)
        {
            return CapabilityResult.Fail(ex.Message, "invalid_arguments");
        }

        var collection = await GitDiffService.InspectAsync(_git, repo, query, cancellationToken).ConfigureAwait(false);
        if (collection.Diff is null)
        {
            return DiffArgumentSupport.ToFailure(collection);
        }

        return JsonOutput.Ok(collection.Diff.ToJson(), collection.Diff.Warnings);
    }
}
