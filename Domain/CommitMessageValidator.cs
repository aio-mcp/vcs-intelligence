using System.Text.RegularExpressions;

namespace AioMcp.Plugins.VcsIntelligence.Domain;

internal sealed record CommitValidationIssue(string Code, string Message, int? Line = null);

internal sealed record ParsedCommitMessage(
    string? Type,
    string? Scope,
    string? Description,
    bool Breaking,
    bool IsMerge,
    bool IsRevert,
    bool IsFixupSquash);

internal sealed record CommitValidationResult(
    bool Valid,
    string Convention,
    IReadOnlyList<CommitValidationIssue> Errors,
    IReadOnlyList<CommitValidationIssue> Warnings,
    ParsedCommitMessage Parsed)
{
    public object ToJson() => new
    {
        valid = Valid,
        convention = Convention,
        errors = Errors.Select(issue => new { code = issue.Code, message = issue.Message, line = issue.Line }),
        warnings = Warnings.Select(issue => new { code = issue.Code, message = issue.Message, line = issue.Line }),
        parsed = new
        {
            type = Parsed.Type,
            scope = Parsed.Scope,
            description = Parsed.Description,
            breaking = Parsed.Breaking,
            isMerge = Parsed.IsMerge,
            isRevert = Parsed.IsRevert,
            isFixupSquash = Parsed.IsFixupSquash
        }
    };
}

/// <summary>
/// Deterministically validates commit messages against structural Git conventions and optionally
/// Conventional Commits. Repository-specific styles can be selected with the convention argument.
/// </summary>
internal static partial class CommitMessageValidator
{
    public const int SubjectIdealLimit = 50;
    public const int SubjectHardLimit = 72;
    public const int BodyLineLimit = 72;

    internal static readonly IReadOnlyList<string> ConventionalTypes =
    [
        "feat", "fix", "docs", "style", "refactor", "perf", "test", "build", "ci", "chore", "revert"
    ];

    private static readonly HashSet<string> ConventionalTypeSet = new(ConventionalTypes, StringComparer.Ordinal);

    [GeneratedRegex("^(?<type>[a-z]+)(?:\\((?<scope>[^()\\r\\n]+)\\))?(?<breaking>!)?: (?<description>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ConventionalHeaderRegex();

    [GeneratedRegex("^[a-z0-9][a-z0-9._/-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ScopeRegex();

    [GeneratedRegex("^(fixup|squash)! ", RegexOptions.CultureInvariant)]
    private static partial Regex FixupRegex();

    public static CommitValidationResult Validate(string? message, string convention)
    {
        var normalizedConvention = convention.ToLowerInvariant();
        var errors = new List<CommitValidationIssue>();
        var warnings = new List<CommitValidationIssue>();

        if (string.IsNullOrWhiteSpace(message))
        {
            errors.Add(new CommitValidationIssue("empty_message", "A non-empty commit message is required."));
            return new CommitValidationResult(false, normalizedConvention, errors, warnings, new ParsedCommitMessage(null, null, null, false, false, false, false));
        }

        var text = message.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n');
        var lines = text.Split('\n', StringSplitOptions.None);
        var subject = lines[0];

        var isMerge = subject.StartsWith("Merge ", StringComparison.Ordinal);
        var isRevert = subject.StartsWith("Revert \"", StringComparison.Ordinal);
        var isFixupSquash = FixupRegex().IsMatch(subject);

        var parsedType = (string?)null;
        var parsedScope = (string?)null;
        var parsedDescription = (string?)null;
        var breaking = false;

        if (string.IsNullOrWhiteSpace(subject))
        {
            errors.Add(new CommitValidationIssue("empty_subject", "The commit subject (first line) must not be empty.", 1));
        }
        else
        {
            if (subject != subject.TrimEnd())
            {
                warnings.Add(new CommitValidationIssue("trailing_whitespace", "Remove trailing whitespace from the subject.", 1));
            }

            if (subject.StartsWith(' '))
            {
                errors.Add(new CommitValidationIssue("leading_whitespace", "The subject must not start with whitespace.", 1));
            }

            if (subject.EndsWith('.'))
            {
                warnings.Add(new CommitValidationIssue("subject_period", "Omit the trailing period from the commit subject.", 1));
            }

            if (subject.Length > SubjectHardLimit)
            {
                errors.Add(new CommitValidationIssue("subject_too_long", $"Subject is {subject.Length} characters; keep it at most {SubjectHardLimit}.", 1));
            }
            else if (subject.Length > SubjectIdealLimit)
            {
                warnings.Add(new CommitValidationIssue("subject_long", $"Subject is {subject.Length} characters; aim for {SubjectIdealLimit} or fewer.", 1));
            }

            if (subject.Length < 10 && !isMerge && !isFixupSquash)
            {
                warnings.Add(new CommitValidationIssue("subject_short", "Subject is very short; describe the change clearly.", 1));
            }

            var conventionalRequired = normalizedConvention == "conventional";
            var conventionalAllowed = normalizedConvention is "auto" or "conventional";
            var match = ConventionalHeaderRegex().Match(subject);
            var special = isMerge || isRevert || isFixupSquash;

            if (match.Success)
            {
                parsedType = match.Groups["type"].Value;
                parsedScope = match.Groups["scope"].Success ? match.Groups["scope"].Value : null;
                parsedDescription = match.Groups["description"].Value;
                breaking = match.Groups["breaking"].Success;

                if (conventionalAllowed && !special)
                {
                    if (!ConventionalTypeSet.Contains(parsedType))
                    {
                        errors.Add(new CommitValidationIssue(
                            "conventional_type",
                            $"Unknown Conventional Commit type '{parsedType}'. Use one of: {string.Join(", ", ConventionalTypes)}.",
                            1));
                    }

                    if (parsedScope is not null && !ScopeRegex().IsMatch(parsedScope))
                    {
                        errors.Add(new CommitValidationIssue(
                            "conventional_scope",
                            "Conventional Commit scope must start with a lowercase letter or digit and contain only lowercase letters, digits, '.', '_', '-' or '/'.",
                            1));
                    }
                }
            }
            else if (conventionalRequired && !special)
            {
                errors.Add(new CommitValidationIssue(
                    "conventional_format",
                    "Subject must follow '<type>(<scope>)!: <description>' (for example 'feat(auth): add token refresh').",
                    1));
            }
        }

        if (lines.Length > 1)
        {
            if (lines[1].Trim().Length != 0)
            {
                errors.Add(new CommitValidationIssue("body_separator", "Leave the second line blank between the subject and the body.", 2));
            }

            var previousBlank = false;
            var blankRun = 0;
            for (var index = 2; index < lines.Length; index++)
            {
                var line = lines[index];
                var lineNumber = index + 1;
                if (line.Length == 0)
                {
                    blankRun++;
                    if (blankRun > 1)
                    {
                        warnings.Add(new CommitValidationIssue("consecutive_blank_lines", "Avoid consecutive blank lines in the commit body.", lineNumber));
                    }

                    previousBlank = true;
                    continue;
                }

                blankRun = 0;
                if (line != line.TrimEnd())
                {
                    warnings.Add(new CommitValidationIssue("trailing_whitespace", "Remove trailing whitespace from body lines.", lineNumber));
                }

                if (line.Length > BodyLineLimit)
                {
                    warnings.Add(new CommitValidationIssue("body_line_long", $"Body line is {line.Length} characters; wrap at {BodyLineLimit} characters.", lineNumber));
                }

                if (line.StartsWith("BREAKING CHANGE:", StringComparison.Ordinal) ||
                    line.StartsWith("BREAKING-CHANGE:", StringComparison.Ordinal))
                {
                    breaking = true;
                }

                previousBlank = false;
            }

            _ = previousBlank;
        }

        var parsed = new ParsedCommitMessage(
            parsedType,
            parsedScope,
            parsedDescription,
            breaking,
            isMerge,
            isRevert,
            isFixupSquash);

        return new CommitValidationResult(errors.Count == 0, normalizedConvention, errors, warnings, parsed);
    }
}
