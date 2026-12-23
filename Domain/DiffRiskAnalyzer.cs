using System.Text.RegularExpressions;

namespace AioMcp.Plugins.VcsIntelligence.Domain;

internal sealed record ReviewFinding(
    string Rule,
    string Severity,
    string Message,
    string? File = null,
    int? Line = null,
    string? Suggestion = null);

/// <summary>
/// Deterministic pre-review checks over changed paths and added patch lines. It flags common hazards
/// (secrets, accidental sensitive files, generated artefacts, conflict markers and oversized changes)
/// without attempting to replace language-aware CodeIntelligence diagnostics.
/// </summary>
internal static partial class DiffRiskAnalyzer
{
    private const int LargeFileChangeLines = 800;
    private const int LargeChangesetFiles = 40;

    private static readonly string[] SensitiveExtensions = [".pem", ".key", ".p12", ".pfx", ".jks", ".keystore"];
    private static readonly string[] SafeEnvExampleSuffixes = [".example", ".sample", ".template", ".dist", ".defaults"];

    [GeneratedRegex(@"(^|/)\.env(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnvFileRegex();

    [GeneratedRegex(@"(^|/)(id_rsa|id_dsa|id_ecdsa|id_ed25519)(\.pub)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrivateKeyFileRegex();

    [GeneratedRegex(@"(^|/)(credentials|secrets?)(\.[a-z0-9]+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CredentialsFileRegex();

    [GeneratedRegex(@"(^|/)(bin|obj|dist|build|target|node_modules|coverage|__pycache__|\.next|\.nuxt|out|artifacts)/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GeneratedDirectoryRegex();

    [GeneratedRegex(@"\.(min\.js|min\.css|map|class|dll|exe|so|dylib|zip|tar|gz|jar|war|nupkg)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArtefactExtensionRegex();

    [GeneratedRegex(@"(^|\+)(<<<<<<<|>>>>>>>|=======)( |$)", RegexOptions.CultureInvariant)]
    private static partial Regex ConflictMarkerRegex();

    [GeneratedRegex(@"AKIA[0-9A-Z]{16}", RegexOptions.CultureInvariant)]
    private static partial Regex AwsKeyRegex();

    [GeneratedRegex(@"gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----", RegexOptions.CultureInvariant)]
    private static partial Regex PrivateKeyBlockRegex();

    [GeneratedRegex(@"xox[baprs]-[0-9A-Za-z-]{10,}", RegexOptions.CultureInvariant)]
    private static partial Regex SlackTokenRegex();

    [GeneratedRegex(@"(?i)(password|passwd|pwd|secret|api[_-]?key|access[_-]?token|auth[_-]?token)\s*[:=]\s*[""'][^""']{8,}[""']", RegexOptions.CultureInvariant)]
    private static partial Regex SecretAssignmentRegex();

    public static IReadOnlyList<ReviewFinding> Analyze(IReadOnlyList<GitChangedFile> files, string patch, int? maxFindings = null)
    {
        var findings = new List<ReviewFinding>();

        foreach (var file in files)
        {
            var path = file.Path;
            var normalized = path.Replace('\\', '/');

            if (IsSensitiveFile(normalized))
            {
                findings.Add(new ReviewFinding(
                    "vcs.review.sensitive-file",
                    "high",
                    $"Sensitive file '{normalized}' is part of this change.",
                    normalized,
                    null,
                    "Remove the file from the change, add it to .gitignore and rotate any exposed credentials."));
            }
            else if (GeneratedDirectoryRegex().IsMatch(normalized) || ArtefactExtensionRegex().IsMatch(normalized))
            {
                findings.Add(new ReviewFinding(
                    "vcs.review.generated-artifact",
                    "low",
                    $"Build or generated artefact '{normalized}' appears to be committed.",
                    normalized,
                    null,
                    "Confirm the file belongs in version control; otherwise remove it and add the pattern to .gitignore."));
            }

            var changedLines = (file.Additions ?? 0) + (file.Deletions ?? 0);
            if (changedLines > LargeFileChangeLines)
            {
                findings.Add(new ReviewFinding(
                    "vcs.review.large-change",
                    "medium",
                    $"'{normalized}' changes {changedLines} lines, which is hard to review reliably.",
                    normalized,
                    null,
                    "Split the change into smaller, focused commits or exclude generated content."));
            }
        }

        if (files.Count > LargeChangesetFiles)
        {
            findings.Add(new ReviewFinding(
                "vcs.review.large-changeset",
                "medium",
                $"The change touches {files.Count} files; large changesets receive less effective review.",
                null,
                null,
                "Split unrelated work into separate commits or pull requests."));
        }

        if (!string.IsNullOrEmpty(patch))
        {
            AnalyzePatch(patch, findings);
        }

        var ordered = findings
            .OrderByDescending(finding => finding.Severity switch { "high" => 3, "medium" => 2, _ => 1 })
            .ThenBy(finding => finding.File, StringComparer.Ordinal)
            .ThenBy(finding => finding.Rule, StringComparer.Ordinal)
            .ToList();

        return maxFindings is int limit && ordered.Count > limit
            ? ordered.Take(limit).ToList()
            : ordered;
    }

    private static bool IsSensitiveFile(string path)
    {
        var fileName = path.Split('/')[^1];
        if (EnvFileRegex().IsMatch(path) &&
            !SafeEnvExampleSuffixes.Any(suffix => fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (PrivateKeyFileRegex().IsMatch(path) && !fileName.EndsWith(".pub", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (SensitiveExtensions.Any(extension => fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return CredentialsFileRegex().IsMatch(path) &&
               !fileName.EndsWith(".example", StringComparison.OrdinalIgnoreCase) &&
               !fileName.EndsWith(".sample", StringComparison.OrdinalIgnoreCase) &&
               !fileName.EndsWith(".template", StringComparison.OrdinalIgnoreCase);
    }

    private static void AnalyzePatch(string patch, List<ReviewFinding> findings)
    {
        string? currentFile = null;
        var newLineNumber = 0;
        var reportedSecretRules = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawLine in patch.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("+++ b/", StringComparison.Ordinal))
            {
                currentFile = line[6..];
                continue;
            }

            if (line.StartsWith("+++ /dev/null", StringComparison.Ordinal))
            {
                currentFile = null;
                continue;
            }

            if (line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                var plusIndex = line.IndexOf('+');
                if (plusIndex >= 0)
                {
                    var end = plusIndex + 1;
                    while (end < line.Length && char.IsDigit(line[end]))
                    {
                        end++;
                    }

                    _ = int.TryParse(line.AsSpan(plusIndex + 1, end - plusIndex - 1), out newLineNumber);
                }

                continue;
            }

            if (line.StartsWith('+'))
            {
                if (!line.StartsWith("+++", StringComparison.Ordinal))
                {
                    AnalyzeAddedLine(line[1..], currentFile, newLineNumber, findings, reportedSecretRules);
                }

                newLineNumber++;
            }
            else if (!line.StartsWith('-'))
            {
                newLineNumber++;
            }
        }
    }

    private static void AnalyzeAddedLine(
        string content,
        string? file,
        int lineNumber,
        List<ReviewFinding> findings,
        HashSet<string> reportedSecretRules)
    {
        if (ConflictMarkerRegex().IsMatch(content))
        {
            findings.Add(new ReviewFinding(
                "vcs.review.conflict-marker",
                "high",
                "A merge conflict marker was added to the file.",
                file,
                lineNumber > 0 ? lineNumber : null,
                "Resolve the conflict and remove all conflict markers before committing."));
        }

        if (AwsKeyRegex().IsMatch(content))
        {
            AddSecretFinding(findings, reportedSecretRules, "vcs.review.secret-aws", "A value resembling an AWS access key was added.", file, lineNumber);
        }

        if (GitHubTokenRegex().IsMatch(content))
        {
            AddSecretFinding(findings, reportedSecretRules, "vcs.review.secret-github-token", "A value resembling a GitHub token was added.", file, lineNumber);
        }

        if (PrivateKeyBlockRegex().IsMatch(content))
        {
            AddSecretFinding(findings, reportedSecretRules, "vcs.review.secret-private-key", "A private key block was added.", file, lineNumber);
        }

        if (SlackTokenRegex().IsMatch(content))
        {
            AddSecretFinding(findings, reportedSecretRules, "vcs.review.secret-slack-token", "A value resembling a Slack token was added.", file, lineNumber);
        }

        if (SecretAssignmentRegex().IsMatch(content))
        {
            AddSecretFinding(findings, reportedSecretRules, "vcs.review.secret-assignment", "A hard-coded credential-like assignment was added.", file, lineNumber);
        }
    }

    private static void AddSecretFinding(
        List<ReviewFinding> findings,
        HashSet<string> reportedSecretRules,
        string rule,
        string message,
        string? file,
        int lineNumber)
    {
        var key = $"{rule}:{file}";
        if (!reportedSecretRules.Add(key))
        {
            return;
        }

        findings.Add(new ReviewFinding(
            rule,
            "high",
            message,
            file,
            lineNumber > 0 ? lineNumber : null,
            "Remove the secret from the change, rotate it if it was exposed, and load it from environment variables or an approved secret store."));
    }
}
