using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace ScopeReceipt;

internal static class CheckRunner
{
    public const int MaxLogChars = 12_000;

    public static async Task<CheckEvidence> RunAsync(
        ValidatedCheck check,
        string repositoryRoot,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = check.Command[0],
            WorkingDirectory = repositoryRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in check.Command.Skip(1))
        {
            startInfo.ArgumentList.Add(argument);
        }

        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                stopwatch.Stop();
                return FailedStart(check, startedAt, stopwatch.ElapsedMilliseconds, "Process.Start returned false.");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            stopwatch.Stop();
            return FailedStart(check, startedAt, stopwatch.ElapsedMilliseconds, ex.Message);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        var timedOut = false;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(check.TimeoutSeconds)))
        {
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                timedOut = true;
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    // The process may already have exited between cancellation and Kill.
                }

                await process.WaitForExitAsync(CancellationToken.None);
            }
        }

        var rawStdout = await stdoutTask;
        var rawStderr = await stderrTask;
        stopwatch.Stop();
        cancellationToken.ThrowIfCancellationRequested();

        var stdout = Truncate(rawStdout, out var stdoutTruncated);
        var stderr = Truncate(rawStderr, out var stderrTruncated);
        var status = timedOut ? "timeout" : process.ExitCode == 0 ? "pass" : "fail";

        return new CheckEvidence
        {
            Name = check.Name,
            Command = check.Command.ToList(),
            Status = status,
            ExitCode = timedOut ? null : process.ExitCode,
            DurationMs = stopwatch.ElapsedMilliseconds,
            StartedAt = startedAt,
            Stdout = stdout,
            Stderr = stderr,
            StdoutTruncated = stdoutTruncated,
            StderrTruncated = stderrTruncated,
            Error = null
        };
    }

    private static CheckEvidence FailedStart(
        ValidatedCheck check,
        DateTimeOffset startedAt,
        long durationMs,
        string message)
    {
        return new CheckEvidence
        {
            Name = check.Name,
            Command = check.Command.ToList(),
            Status = "fail",
            ExitCode = null,
            DurationMs = durationMs,
            StartedAt = startedAt,
            Stdout = string.Empty,
            Stderr = string.Empty,
            StdoutTruncated = false,
            StderrTruncated = false,
            Error = message
        };
    }

    private static string Truncate(string text, out bool truncated)
    {
        if (text.Length <= MaxLogChars)
        {
            truncated = false;
            return text;
        }

        truncated = true;
        return text[..MaxLogChars];
    }
}
