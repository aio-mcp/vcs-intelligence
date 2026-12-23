using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AioMcp.Plugins.VcsIntelligence.Infrastructure;

/// <summary>Captured outcome of an external process invocation.</summary>
internal sealed record ProcessOutcome(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    string? StartError = null)
{
    /// <summary>True when the process could be started.</summary>
    public bool Started => StartError is null;

    /// <summary>True when the process started, finished before the timeout and returned exit code zero.</summary>
    public bool Succeeded => Started && !TimedOut && ExitCode == 0;
}

/// <summary>
/// Runs an external executable with argument-list quoting, captured UTF-8 output, optional standard input,
/// timeout handling and cooperative cancellation. Native tools are never invoked through a shell.
/// </summary>
internal static class ProcessRunner
{
    public static async Task<ProcessOutcome> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        string? standardInput,
        TimeSpan timeout,
        IReadOnlyDictionary<string, string?>? environment,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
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

        if (environment is not null)
        {
            foreach (var pair in environment)
            {
                if (pair.Value is null)
                {
                    startInfo.Environment.Remove(pair.Key);
                }
                else
                {
                    startInfo.Environment[pair.Key] = pair.Value;
                }
            }
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new ProcessOutcome(-1, string.Empty, string.Empty, false, "The process could not be started.");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new ProcessOutcome(-1, string.Empty, string.Empty, false, ex.Message);
        }

        var standardOutputTask = process.StandardOutput.ReadToEndAsync();
        var standardErrorTask = process.StandardError.ReadToEndAsync();

        try
        {
            if (standardInput is not null)
            {
                await process.StandardInput.WriteAsync(standardInput.AsMemory(), CancellationToken.None).ConfigureAwait(false);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The child exited before consuming standard input; its exit code and stderr describe the failure.
        }
        catch (ObjectDisposedException)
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
            await ObserveCompletionAsync(process, standardOutputTask, standardErrorTask).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            Kill(process);
            await ObserveCompletionAsync(process, standardOutputTask, standardErrorTask).ConfigureAwait(false);
        }

        var standardOutput = await SafeReadAsync(standardOutputTask).ConfigureAwait(false);
        var standardError = await SafeReadAsync(standardErrorTask).ConfigureAwait(false);
        var exitCode = timedOut ? -1 : SafeExitCode(process);
        return new ProcessOutcome(exitCode, standardOutput, standardError, timedOut);
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }

    private static async Task ObserveCompletionAsync(Process process, Task<string> stdout, Task<string> stderr)
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or OperationCanceledException)
        {
        }

        _ = SafeReadAsync(stdout);
        _ = SafeReadAsync(stderr);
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

    private static int SafeExitCode(Process process)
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
