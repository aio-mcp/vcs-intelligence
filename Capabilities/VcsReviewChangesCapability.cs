using System.Text.Json.Nodes;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AioMcp.Plugins.VcsIntelligence.Domain;
using AioMcp.Plugins.VcsIntelligence.Infrastructure;

namespace AioMcp.Plugins.VcsIntelligence.Capabilities;

/// <summary>
/// Prepares a change for review: collects the requested diff, runs deterministic risk checks
/// (secrets, sensitive files, generated artefacts, conflict markers, large changes) and optionally
/// requests language diagnostics from CodeIntelligence instead of re-implementing code analysis.
/// </summary>
public sealed class VcsReviewChangesCapability : ICapability
{
    /// <summary>The stable capability identifier.</summary>
    public const string CapabilityId = "vcs.changes.review";

    private static readonly (string Language, string Extension, string CapabilityId, object Arguments)[] AnalysisPlan =
    [
        ("csharp", ".cs", "codeintelligence.csharp.diagnostics", new { no_restore = true, max_diagnostics = 50, severity = new[] { "error", "warning" } }),
        ("python", ".py", "codeintelligence.python.diagnostics", new { include_ruff = true, max_diagnostics = 50, severity = new[] { "error", "warning" } }),
        ("typescript", ".ts", "codeintelligence.typescript.diagnostics", new { max_diagnostics = 50 }),
        ("typescript", ".tsx", "codeintelligence.typescript.diagnostics", new { max_diagnostics = 50 }),
        ("rust", ".rs", "codeintelligence.rust.diagnostics", new { max_diagnostics = 50 })
    ];

    private readonly GitRunner _git;

    /// <summary>Creates the capability using the default Git executable.</summary>
    public VcsReviewChangesCapability() : this(new GitRunner())
    {
    }

    internal VcsReviewChangesCapability(GitRunner git)
    {
        _git = git;
    }

    /// <summary>Describes the review-preparation capability.</summary>
    public CapabilityDescriptor Describe() => new()
    {
        Id = CapabilityId,
        Name = "Review Git Changes",
        Description =
            "Collects a structured diff for review, flags risky changes (possible secrets, sensitive files, generated artefacts, " +
            "conflict markers, oversized changes) and, when enabled, requests CodeIntelligence language diagnostics for changed files. " +
            "Does not commit, push or modify the repository.",
        Tags = ["vcs", "git", "review", "diff", "changes", "code.review", "read", "security", "static-analysis"],
        Categories = ["vcs", "git", "software.version-control", "software.code-review"],
        Inputs = ["project"],
        Outputs = ["review-context"],
        Permissions = [AioPermission.FileSystemRead, AioPermission.GitRead, AioPermission.ProcessExecution],
        Skills = ["vcs-review-changes", "vcs-code-review", "vcs-procedure-review-changes", "vcs-procedure-prepare-review"],
        OptionalRequires = ["codeintelligence.file.tokens", "codeintelligence.symbol.context"],
        InputSchema = JsonNode.Parse("""
            {
              "type": "object",
              "properties": {
                "scope": {
                  "type": "string",
                  "enum": ["working", "staged", "unstaged", "branch", "commit", "range"],
                  "description": "Diff scope to review. Defaults to working (all uncommitted changes vs HEAD)."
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
                "include_patch": {
                  "type": "boolean",
                  "description": "Include bounded unified patch text in the review context. Defaults to true."
                },
                "max_patch_chars": {
                  "type": "integer",
                  "minimum": 1000,
                  "maximum": 500000,
                  "description": "Maximum patch characters returned. Defaults to 80000."
                },
                "analyze": {
                  "type": "boolean",
                  "description": "Request CodeIntelligence language diagnostics for changed source files when available. Defaults to true."
                },
                "max_findings": {
                  "type": "integer",
                  "minimum": 1,
                  "maximum": 200,
                  "description": "Maximum deterministic findings returned. Defaults to 50."
                }
              },
              "additionalProperties": false
            }
            """)
    };

    /// <summary>Collects the review context and optional CodeIntelligence diagnostics.</summary>
    public async Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken)
    {
        if (!DiffArgumentSupport.TryParse(invocation.Arguments, true, 80_000, out var arguments, out var argumentError))
        {
            return CapabilityResult.Fail(argumentError!, "invalid_arguments");
        }

        bool analyze;
        int maxFindings;
        try
        {
            analyze = CapabilityArguments.GetOptionalBool(invocation.Arguments, "analyze", true);
            maxFindings = CapabilityArguments.GetOptionalInt(invocation.Arguments, "max_findings", 50, 1, 200);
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

        var diff = collection.Diff;
        var findings = DiffRiskAnalyzer.Analyze(diff.Files, diff.Patch, maxFindings);
        var (analyzed, codeIntelligence) = analyze
            ? await AnalyzeWithCodeIntelligenceAsync(invocation, diff.Files, cancellationToken).ConfigureAwait(false)
            : (false, new { status = "skipped", analyses = Array.Empty<object>() });

        var payload = new
        {
            scope = diff.Scope,
            @base = diff.BaseRef,
            commit = diff.CommitRef,
            from = diff.FromRef,
            to = diff.ToRef,
            hasChanges = diff.HasChanges,
            files = diff.Files.Select(file => new
            {
                path = file.Path,
                status = file.Status,
                originalPath = file.OriginalPath,
                additions = file.Additions,
                deletions = file.Deletions,
                binary = file.Binary
            }),
            summary = new
            {
                filesChanged = diff.Files.Count,
                additions = diff.Additions,
                deletions = diff.Deletions,
                binaryFiles = diff.BinaryFiles,
                findings = findings.Count,
                highSeverityFindings = findings.Count(finding => finding.Severity == "high"),
                codeIntelligenceAnalyzed = analyzed
            },
            findings,
            patch = diff.Patch,
            patchTruncated = diff.PatchTruncated,
            codeIntelligence,
            warnings = diff.Warnings,
            nextSteps = BuildNextSteps(findings)
        };

        return JsonOutput.Ok(payload, diff.Warnings);
    }

    private async Task<(bool Analyzed, object Result)> AnalyzeWithCodeIntelligenceAsync(
        CapabilityInvocation invocation,
        IReadOnlyList<GitChangedFile> files,
        CancellationToken cancellationToken)
    {
        var execution = invocation.Execution;
        if (execution is null)
        {
            return (false, new { status = "unavailable", reason = "No execution context is available for capability composition.", analyses = Array.Empty<object>() });
        }

        var changedExtensions = new HashSet<string>(
            files.Select(file => Path.GetExtension(file.Path)).Where(extension => !string.IsNullOrEmpty(extension)),
            StringComparer.OrdinalIgnoreCase);

        var plan = AnalysisPlan
            .Where(item => changedExtensions.Contains(item.Extension))
            .GroupBy(item => item.CapabilityId, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();

        if (plan.Count == 0)
        {
            return (false, new { status = "not_applicable", reason = "No changed files match a supported language diagnostics capability.", analyses = Array.Empty<object>() });
        }

        var analyses = new List<object>();
        var anySuccess = false;
        foreach (var item in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var child = await execution.InvokeAsync(
                    item.CapabilityId,
                    AioJson.FromObject(item.Arguments),
                    cancellationToken).ConfigureAwait(false);

                if (child.Success)
                {
                    anySuccess = true;
                    analyses.Add(new
                    {
                        capabilityId = item.CapabilityId,
                        language = item.Language,
                        success = true,
                        output = child.Output
                    });
                }
                else
                {
                    analyses.Add(new
                    {
                        capabilityId = item.CapabilityId,
                        language = item.Language,
                        success = false,
                        available = !IsUnavailable(child.ErrorCode),
                        errorCode = child.ErrorCode,
                        error = child.Error
                    });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                analyses.Add(new
                {
                    capabilityId = item.CapabilityId,
                    language = item.Language,
                    success = false,
                    available = false,
                    error = ex.Message
                });
            }
        }

        return (anySuccess, new { status = anySuccess ? "analyzed" : "unavailable", analyses });
    }

    private static bool IsUnavailable(string? errorCode) =>
        errorCode is "capability_not_found" or "dependency_unavailable" or "unknown_capability" or "plugin_not_found" or "permission_denied" or "permission_denied_by_policy";

    private static IReadOnlyList<string> BuildNextSteps(IReadOnlyList<ReviewFinding> findings)
    {
        var steps = new List<string>();
        if (findings.Any(finding => finding.Severity == "high"))
        {
            steps.Add("Resolve high-severity findings before committing or pushing.");
        }

        if (findings.Count == 0)
        {
            steps.Add("Inspect the patch and CodeIntelligence diagnostics, then stage and commit focused changes.");
        }
        else
        {
            steps.Add("Address or consciously accept each finding, then re-run vcs.changes.review on the final diff.");
        }

        return steps;
    }
}
