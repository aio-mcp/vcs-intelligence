namespace AioMcp.Plugins.VcsIntelligence.GitLab.Infrastructure;

internal sealed record CliOutcome(int ExitCode, string StandardOutput, string StandardError, bool TimedOut, string? StartError = null)
{
    public bool Started => StartError is null;
    public bool Succeeded => Started && !TimedOut && ExitCode == 0;
}

internal interface IVendorCli
{
    Task<CliOutcome> RunAsync(string workingDirectory, IReadOnlyList<string> arguments, string? standardInput, CancellationToken cancellationToken);
}

/// <summary>Runs the GitLab CLI (glab) non-interactively with argument-list quoting and captured UTF-8 output.</summary>
internal sealed class GlabCli : IVendorCli
{
    private static readonly IReadOnlyDictionary<string, string?> Environment = new Dictionary<string, string?>
    {
        ["NO_COLOR"] = "1",
        ["GLAB_NO_PROMPT"] = "1",
        ["LC_ALL"] = "C"
    };

    private readonly string _executable;

    public GlabCli(string? executable = null)
    {
        var configured = executable ?? System.Environment.GetEnvironmentVariable("VCS_GLAB_EXECUTABLE");
        _executable = string.IsNullOrWhiteSpace(configured) ? "glab" : configured.Trim();
    }

    public Task<CliOutcome> RunAsync(string workingDirectory, IReadOnlyList<string> arguments, string? standardInput, CancellationToken cancellationToken) =>
        VendorProcess.RunAsync(_executable, arguments, workingDirectory, standardInput, TimeSpan.FromSeconds(120), Environment, cancellationToken);
}

internal static class VendorProcess
{
    public static async Task<CliOutcome> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        string? standardInput,
        TimeSpan timeout,
        IReadOnlyDictionary<string, string?> environment,
        CancellationToken cancellationToken)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var pair in environment)
        {
            startInfo.Environment[pair.Key] = pair.Value;
        }

        using var process = new System.Diagnostics.Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new CliOutcome(-1, string.Empty, string.Empty, false, "The process could not be started.");
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new CliOutcome(-1, string.Empty, string.Empty, false, ex.Message);
        }

        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            if (standardInput is not null)
            {
                await process.StandardInput.WriteAsync(standardInput.AsMemory(), CancellationToken.None).ConfigureAwait(false);
            }

            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }

        var timedOut = false;
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Kill(process);
            throw;
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            Kill(process);
        }

        var output = await SafeReadAsync(stdout).ConfigureAwait(false);
        var error = await SafeReadAsync(stderr).ConfigureAwait(false);
        return new CliOutcome(timedOut ? -1 : SafeExitCode(process), output, error, timedOut);
    }

    private static void Kill(System.Diagnostics.Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }
    }

    private static async Task<string> SafeReadAsync(Task<string> task)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return string.Empty;
        }
    }

    private static int SafeExitCode(System.Diagnostics.Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }
}

internal static class VendorArgs
{
    public static string? OptionalString(JsonElement arguments, string property)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => null,
            _ => throw new ArgumentException($"Argument '{property}' must be a string.")
        };
    }

    public static string RequiredString(JsonElement arguments, string property)
    {
        var value = OptionalString(arguments, property);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Argument '{property}' is required and must be a non-empty string.");
        }

        return value.Trim();
    }

    public static bool OptionalBool(JsonElement arguments, string property, bool defaultValue)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(property, out var value))
        {
            return defaultValue;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => defaultValue,
            _ => throw new ArgumentException($"Argument '{property}' must be a boolean.")
        };
    }

    public static int OptionalInt(JsonElement arguments, string property, int defaultValue, int minimum, int maximum)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(property, out var value))
        {
            return defaultValue;
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return defaultValue;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            if (number < minimum || number > maximum)
            {
                throw new ArgumentException($"Argument '{property}' must be between {minimum} and {maximum}.");
            }

            return number;
        }

        throw new ArgumentException($"Argument '{property}' must be an integer.");
    }

    public static IReadOnlyList<string> OptionalStringList(JsonElement arguments, string property)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(property, out var value))
        {
            return [];
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var single = value.GetString();
            return string.IsNullOrWhiteSpace(single) ? [] : [single];
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var list = new List<string>();
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    throw new ArgumentException($"Argument '{property}' must contain only strings.");
                }

                var text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    list.Add(text);
                }
            }

            return list;
        }

        throw new ArgumentException($"Argument '{property}' must be a string or an array of strings.");
    }

    public static string OptionalEnum(JsonElement arguments, string property, string defaultValue, params string[] allowed)
    {
        var value = OptionalString(arguments, property);
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        var match = allowed.FirstOrDefault(item => string.Equals(item, value.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw new ArgumentException($"Argument '{property}' must be one of: {string.Join(", ", allowed)}.");
    }
}

internal sealed record ApiOutcome(bool Success, JsonNode? Data, string? Error, string? ErrorCode);

internal static class VendorJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public static JsonNode? From<T>(T value) => JsonSerializer.SerializeToNode(value, Options);

    public static CapabilityResult Ok<T>(T value, IReadOnlyList<string>? warnings = null) =>
        CapabilityResult.Ok(From(value), warnings ?? Array.Empty<string>());

    public static CapabilityResult Failed<T>(string error, string errorCode, T details) => new()
    {
        Success = false,
        Error = error,
        ErrorCode = errorCode,
        Output = From(details)
    };

    public static string Truncate(string value, int max = 1500) => value.Length <= max ? value : value[..max] + "…";
}

/// <summary>Shared GitLab project resolution and REST helpers used by the GitLab capability classes.</summary>
internal static class GitLabSupport
{
    public static string? ParseSlug(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        var configuredHost = (System.Environment.GetEnvironmentVariable("VCS_GITLAB_HOST") ?? "gitlab.com").Trim().ToLowerInvariant();
        if (text.StartsWith("git@", StringComparison.OrdinalIgnoreCase))
        {
            var withoutUser = text["git@".Length..];
            var colon = withoutUser.IndexOf(':');
            if (colon <= 0)
            {
                return null;
            }

            var host = withoutUser[..colon].ToLowerInvariant();
            if (host != configuredHost && host != "gitlab.com")
            {
                return null;
            }

            text = withoutUser[(colon + 1)..];
        }
        else if (text.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var sshUri) || (sshUri.Host.ToLowerInvariant() != configuredHost && sshUri.Host != "gitlab.com"))
            {
                return null;
            }

            text = sshUri.AbsolutePath.Trim('/');
        }
        else if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
        {
            if (uri.Host.ToLowerInvariant() != configuredHost && uri.Host != "gitlab.com")
            {
                return null;
            }

            text = uri.AbsolutePath.Trim('/');
        }
        else if (text.Contains("://", StringComparison.Ordinal) || text.Contains('@'))
        {
            return null;
        }
        else if (text.StartsWith(configuredHost + "/", StringComparison.OrdinalIgnoreCase))
        {
            text = text[(configuredHost.Length + 1)..];
        }

        text = text.Trim('/');
        if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^4];
        }

        var parts = text.Split('/');
        if (parts.Length < 2)
        {
            return null;
        }

        foreach (var part in parts)
        {
            if (part.Length == 0 || part.Length > 100 || part.StartsWith('-') || part.StartsWith('.') || part.EndsWith('.'))
            {
                return null;
            }

            if (!part.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.'))
            {
                return null;
            }
        }

        return string.Join("/", parts);
    }

    public static string ProjectPath(string slug) => "projects/" + Uri.EscapeDataString(slug);

    public static async Task<(string? Slug, CapabilityResult? Failure)> ResolveProjectAsync(
        CapabilityInvocation invocation,
        CancellationToken cancellationToken)
    {
        string? explicitProject;
        try
        {
            explicitProject = VendorArgs.OptionalString(invocation.Arguments, "project")?.Trim();
        }
        catch (ArgumentException ex)
        {
            return (null, CapabilityResult.Fail(ex.Message, "invalid_arguments"));
        }

        if (!string.IsNullOrWhiteSpace(explicitProject))
        {
            var slug = ParseSlug(explicitProject);
            return slug is null
                ? (null, CapabilityResult.Fail("Argument 'project' must be 'group/project' (including subgroups) or a GitLab URL.", "invalid_arguments"))
                : (slug, null);
        }

        if (invocation.Execution is null)
        {
            return (null, CapabilityResult.Fail("No execution context is available to inspect Git remotes; pass project='group/project'.", "project_unresolved"));
        }

        var inspect = await invocation.Execution.InvokeAsync(
            "vcs.repository.inspect",
            AioJson.FromObject(new Dictionary<string, object?>()),
            cancellationToken).ConfigureAwait(false);
        if (!inspect.Success)
        {
            return (null, CapabilityResult.Fail(
                $"Could not inspect Git remotes to resolve the GitLab project: {inspect.Error} Pass project='group/project' explicitly.",
                inspect.ErrorCode ?? "project_unresolved"));
        }

        if (inspect.Output?["remotes"] is JsonArray remotes)
        {
            foreach (var remote in remotes.OfType<JsonObject>())
            {
                foreach (var property in new[] { "pushUrl", "fetchUrl" })
                {
                    var slug = ParseSlug(remote[property]?.GetValue<string>());
                    if (slug is not null)
                    {
                        return (slug, null);
                    }
                }
            }
        }

        return (null, CapabilityResult.Fail(
            "Could not determine the GitLab project from Git remotes. Configure a GitLab remote or pass project='group/project'.",
            "project_unresolved"));
    }

    public static async Task<ApiOutcome> ApiAsync(
        IVendorCli cli,
        string workingDirectory,
        string method,
        string endpoint,
        JsonNode? body,
        CancellationToken cancellationToken)
    {
        var args = new List<string> { "api", endpoint, "--method", method.ToUpperInvariant() };
        string? stdin = null;
        if (body is JsonObject or JsonArray || body is JsonValue)
        {
            args.Add("--input");
            args.Add("-");
            stdin = body is JsonObject or JsonArray ? body.ToJsonString() : body.ToJsonString();
        }

        var outcome = await cli.RunAsync(workingDirectory, args, stdin, cancellationToken).ConfigureAwait(false);
        if (!outcome.Started)
        {
            return new ApiOutcome(false, null,
                $"GitLab CLI (glab) is not available: {outcome.StartError}. Install GitLab CLI and authenticate with glab auth login, or set GITLAB_TOKEN/GL_TOKEN and VCS_GLAB_EXECUTABLE.",
                "glab_unavailable");
        }

        if (!outcome.Succeeded)
        {
            var error = VendorJson.Truncate((outcome.StandardError + "\n" + outcome.StandardOutput).Trim());
            var code = outcome.TimedOut ? "gitlab_api_timeout" : "gitlab_api_failed";
            if (error.Contains("401", StringComparison.OrdinalIgnoreCase) || error.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase) || error.Contains("authentication", StringComparison.OrdinalIgnoreCase))
            {
                code = "gitlab_auth_failed";
            }
            else if (error.Contains("403", StringComparison.OrdinalIgnoreCase) || error.Contains("Forbidden", StringComparison.OrdinalIgnoreCase))
            {
                code = "gitlab_permission_denied";
            }

            return new ApiOutcome(false, null, string.IsNullOrWhiteSpace(error) ? "GitLab API request failed." : error, code);
        }

        if (string.IsNullOrWhiteSpace(outcome.StandardOutput))
        {
            return new ApiOutcome(true, null, null, null);
        }

        try
        {
            return new ApiOutcome(true, JsonNode.Parse(outcome.StandardOutput), null, null);
        }
        catch (JsonException ex)
        {
            return new ApiOutcome(false, null, $"GitLab API returned an unexpected response: {ex.Message}", "gitlab_api_invalid_response");
        }
    }

    public static string GetString(JsonNode? node, string property)
    {
        try
        {
            return node?[property]?.GetValue<string>() ?? string.Empty;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return string.Empty;
        }
    }

    public static string? NullableString(JsonNode? node, string property)
    {
        var value = GetString(node, property);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static CapabilityResult Failure(ApiOutcome outcome, object? context = null) =>
        context is null
            ? CapabilityResult.Fail(outcome.Error ?? "GitLab operation failed.", outcome.ErrorCode ?? "gitlab_api_failed")
            : VendorJson.Failed(outcome.Error ?? "GitLab operation failed.", outcome.ErrorCode ?? "gitlab_api_failed", context);

    public static bool IsNotFound(ApiOutcome outcome) =>
        !outcome.Success && (outcome.Error?.Contains("404", StringComparison.Ordinal) == true || outcome.Error?.Contains("Not Found", StringComparison.OrdinalIgnoreCase) == true);
}
