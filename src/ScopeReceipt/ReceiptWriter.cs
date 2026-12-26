using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ScopeReceipt;

internal static class ReceiptWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static async Task WriteAsync(
        ReceiptDocument receipt,
        string outputDirectory,
        string jsonPath,
        string markdownPath,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(outputDirectory);
        var json = JsonSerializer.Serialize(receipt, JsonOptions) + Environment.NewLine;
        var markdown = BuildMarkdown(receipt);
        await File.WriteAllTextAsync(jsonPath, json, Utf8NoBom, cancellationToken);
        await File.WriteAllTextAsync(markdownPath, markdown, Utf8NoBom, cancellationToken);
    }

    public static async Task<ReceiptDocument> ReadAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new UserErrorException($"Receipt file not found: {path}");
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(path, cancellationToken);
        }
        catch (IOException ex)
        {
            throw new UserErrorException($"Could not read receipt '{path}': {ex.Message}", ex);
        }

        try
        {
            var document = JsonSerializer.Deserialize<ReceiptDocument>(text, JsonOptions);
            return document ?? throw new UserErrorException("Receipt JSON must be an object.");
        }
        catch (JsonException ex)
        {
            throw new UserErrorException($"Invalid receipt JSON: {ex.Message}", ex);
        }
    }

    private static string BuildMarkdown(ReceiptDocument receipt)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# ScopeReceipt");
        builder.AppendLine();
        builder.AppendLine($"**Result:** {receipt.OverallStatus.ToUpperInvariant()}");
        builder.AppendLine();
        builder.AppendLine($"- **Task:** {SingleLine(receipt.Task)}");
        builder.AppendLine($"- **Generated:** {receipt.GeneratedAt:yyyy-MM-dd HH:mm:ss 'UTC'zzz}");
        builder.AppendLine($"- **Tool:** {receipt.Tool} {receipt.ToolVersion} (schema {receipt.SchemaVersion})");
        builder.AppendLine($"- **Working tree stable during checks:** {(receipt.WorkingTreeStable ? "yes" : "no")}");
        builder.AppendLine();

        builder.AppendLine("## Repository");
        builder.AppendLine();
        builder.AppendLine($"- **Branch:** {Inline(receipt.Repository.Branch)}");
        builder.AppendLine($"- **HEAD:** {Inline(receipt.Repository.Head)}");
        builder.AppendLine($"- **Base ref:** {Inline(receipt.Repository.BaseRef)}");
        builder.AppendLine($"- **Base commit:** {Inline(receipt.Repository.BaseCommit)}");
        builder.AppendLine($"- **Worktree fingerprint before checks:** {Inline(receipt.Repository.WorktreeFingerprint)}");
        builder.AppendLine($"- **Worktree fingerprint after checks:** {Inline(receipt.Repository.WorktreeFingerprintAfterChecks)}");
        if (receipt.Repository.ExcludedFromFingerprint.Count > 0)
        {
            builder.AppendLine($"- **Excluded from fingerprint:** {string.Join(", ", receipt.Repository.ExcludedFromFingerprint.Select(Inline))}");
        }

        builder.AppendLine();
        builder.AppendLine("## Scope");
        builder.AppendLine();
        builder.AppendLine($"**Status:** {receipt.Scope.Status.ToUpperInvariant()}");
        builder.AppendLine();
        builder.AppendLine("Allowed path patterns:");
        builder.AppendLine();
        foreach (var pattern in receipt.Scope.AllowedPaths)
        {
            builder.AppendLine($"- {Inline(pattern)}");
        }

        builder.AppendLine();
        builder.AppendLine($"Changed files ({receipt.Scope.ChangedFiles.Count}):");
        builder.AppendLine();
        if (receipt.Scope.ChangedFiles.Count == 0)
        {
            builder.AppendLine("- _(none)_");
        }
        else
        {
            foreach (var path in receipt.Scope.ChangedFiles)
            {
                builder.AppendLine($"- {Inline(path)}");
            }
        }

        builder.AppendLine();
        builder.AppendLine($"Out-of-scope files ({receipt.Scope.OutOfScope.Count}):");
        builder.AppendLine();
        if (receipt.Scope.OutOfScope.Count == 0)
        {
            builder.AppendLine("- _(none)_");
        }
        else
        {
            foreach (var path in receipt.Scope.OutOfScope)
            {
                builder.AppendLine($"- {Inline(path)}");
            }
        }

        builder.AppendLine();
        builder.AppendLine("## Checks");
        builder.AppendLine();
        builder.AppendLine("| Check | Status | Exit code | Duration |");
        builder.AppendLine("|---|---|---:|---:|");
        foreach (var check in receipt.Checks)
        {
            var exit = check.ExitCode.HasValue ? check.ExitCode.Value.ToString() : "—";
            builder.AppendLine($"| {Cell(check.Name)} | {Cell(check.Status.ToUpperInvariant())} | {exit} | {check.DurationMs} ms |");
        }

        foreach (var check in receipt.Checks)
        {
            builder.AppendLine();
            builder.AppendLine($"### {SingleLine(check.Name)}");
            builder.AppendLine();
            builder.AppendLine($"- **Command:** {Inline(FormatCommand(check.Command))}");
            builder.AppendLine($"- **Status:** {check.Status}");
            builder.AppendLine($"- **Exit code:** {(check.ExitCode.HasValue ? check.ExitCode.Value.ToString() : "_(none)_")}");
            builder.AppendLine($"- **Duration:** {check.DurationMs} ms");
            builder.AppendLine($"- **Started:** {check.StartedAt:yyyy-MM-dd HH:mm:ss.fff 'UTC'zzz}");
            if (!string.IsNullOrEmpty(check.Error))
            {
                builder.AppendLine($"- **Error:** {SingleLine(check.Error)}");
            }

            builder.AppendLine();
            builder.AppendLine("**stdout**" + (check.StdoutTruncated ? " _(truncated)_" : string.Empty));
            builder.AppendLine();
            AppendCodeBlock(builder, check.Stdout);
            builder.AppendLine("**stderr**" + (check.StderrTruncated ? " _(truncated)_" : string.Empty));
            builder.AppendLine();
            AppendCodeBlock(builder, check.Stderr);
        }

        builder.AppendLine();
        builder.AppendLine("## Failures");
        builder.AppendLine();
        if (receipt.FailureReasons.Count == 0)
        {
            builder.AppendLine("- _(none)_");
        }
        else
        {
            foreach (var reason in receipt.FailureReasons)
            {
                builder.AppendLine($"- {SingleLine(reason)}");
            }
        }

        builder.AppendLine();
        builder.AppendLine("---");
        builder.AppendLine();
        builder.AppendLine("This receipt records observed local execution. It is not a cryptographic authenticity proof. Re-run the checks or `scopereceipt verify` before relying on it.");
        return builder.ToString();
    }

    private static void AppendCodeBlock(StringBuilder builder, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            builder.AppendLine("_(empty)_");
            builder.AppendLine();
            return;
        }

        var fence = new string('`', Math.Max(3, MaxBacktickRun(text) + 1));
        builder.AppendLine(fence + "text");
        builder.AppendLine(text.TrimEnd('\r', '\n'));
        builder.AppendLine(fence);
        builder.AppendLine();
    }

    private static string FormatCommand(IReadOnlyList<string> command)
    {
        return "[" + string.Join(", ", command.Select(argument =>
            "\"" + argument.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"")) + "]";
    }

    private static string Inline(string text)
    {
        var value = SingleLine(text);
        if (!value.Contains('`'))
        {
            return $"`{value}`";
        }

        var fence = new string('`', MaxBacktickRun(value) + 1);
        return $"{fence} {value} {fence}";
    }

    private static string Cell(string text)
    {
        return SingleLine(text).Replace("|", "\\|");
    }

    private static string SingleLine(string text)
    {
        return text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
    }

    private static int MaxBacktickRun(string text)
    {
        var maximum = 0;
        var current = 0;
        foreach (var character in text)
        {
            if (character == '`')
            {
                current++;
                maximum = Math.Max(maximum, current);
            }
            else
            {
                current = 0;
            }
        }

        return maximum;
    }
}
