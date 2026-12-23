using System.Text;

namespace AioMcp.Plugins.VcsIntelligence.Infrastructure;

/// <summary>
/// Executes the Git CLI non-interactively against a repository directory. Argument lists are passed directly
/// without a shell, paths are never interpreted as options and editors/pagers/prompts are disabled.
/// </summary>
internal sealed class GitRunner
{
    public const int DefaultTimeoutMs = 120_000;
    public const int NetworkTimeoutMs = 300_000;

    private static readonly IReadOnlyDictionary<string, string?> GitEnvironment = new Dictionary<string, string?>
    {
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GIT_EDITOR"] = "true",
        ["GIT_SEQUENCE_EDITOR"] = "true",
        ["GIT_MERGE_AUTOEDIT"] = "no",
        ["GIT_PAGER"] = "cat",
        ["LC_ALL"] = "C",
        ["LANGUAGE"] = "C"
    };

    private readonly string _executable;

    public GitRunner(string? executable = null)
    {
        var configured = executable ?? Environment.GetEnvironmentVariable("VCS_GIT_EXECUTABLE");
        _executable = string.IsNullOrWhiteSpace(configured) ? "git" : configured.Trim();
    }

    /// <summary>The resolved Git executable name or path.</summary>
    public string Executable => _executable;

    public Task<ProcessOutcome> RunAsync(
        string directory,
        IReadOnlyList<string> arguments,
        string? standardInput = null,
        int timeoutMs = DefaultTimeoutMs,
        CancellationToken cancellationToken = default)
    {
        var fullArguments = new List<string>(arguments.Count + 6)
        {
            "--no-pager",
            "-C",
            directory,
            "-c",
            "core.quotepath=false"
        };
        fullArguments.AddRange(arguments);

        return ProcessRunner.RunAsync(
            _executable,
            fullArguments,
            directory,
            standardInput,
            TimeSpan.FromMilliseconds(timeoutMs),
            GitEnvironment,
            cancellationToken);
    }

    /// <summary>Formats a failed Git invocation into an actionable, truncated error message.</summary>
    public static string DescribeFailure(ProcessOutcome outcome)
    {
        if (!outcome.Started)
        {
            return $"The Git executable '{outcome.StartError}' could not be started. Install Git and ensure it is available on PATH (or set VCS_GIT_EXECUTABLE).";
        }

        if (outcome.TimedOut)
        {
            return "The Git command timed out before completing.";
        }

        var error = outcome.StandardError.Trim();
        if (error.Length == 0)
        {
            error = outcome.StandardOutput.Trim();
        }

        if (error.Length == 0)
        {
            return $"Git exited with code {outcome.ExitCode}.";
        }

        const int maxLength = 1500;
        if (error.Length > maxLength)
        {
            error = error[..maxLength] + "…";
        }

        return error;
    }

    /// <summary>Splits command output into non-empty lines without terminators.</summary>
    public static IReadOnlyList<string> Lines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        return text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .ToList();
    }

    /// <summary>Truncates command output for inclusion in structured error details.</summary>
    public static string Truncate(string text, int maxChars = 2000)
    {
        if (text.Length <= maxChars)
        {
            return text;
        }

        return text[..maxChars] + "…";
    }

    /// <summary>Parses Git's NUL-separated path stream.</summary>
    public static List<string> SplitNul(string text)
    {
        var values = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return values;
        }

        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '\0')
            {
                continue;
            }

            values.Add(text[start..index]);
            start = index + 1;
        }

        if (start < text.Length)
        {
            values.Add(text[start..]);
        }

        return values;
    }
}

/// <summary>Convenience helpers shared by Git-backed capabilities.</summary>
internal static class GitErrors
{
    public static AIO.Sdk.Capabilities.CapabilityResult CommandFailed(ProcessOutcome outcome, string errorCode, object? details = null)
    {
        var message = GitRunner.DescribeFailure(outcome);
        if (details is null)
        {
            return AIO.Sdk.Capabilities.CapabilityResult.Fail(message, errorCode);
        }

        return new AIO.Sdk.Capabilities.CapabilityResult
        {
            Success = false,
            Error = message,
            ErrorCode = errorCode,
            Output = JsonOutput.From(details)
        };
    }

    public static AIO.Sdk.Capabilities.CapabilityResult GitUnavailable(ProcessOutcome outcome) =>
        AIO.Sdk.Capabilities.CapabilityResult.Fail(
            $"Git is not available: {outcome.StartError ?? "executable could not be started"}. Install Git and ensure it is on PATH, or set VCS_GIT_EXECUTABLE.",
            "git_unavailable");
}
