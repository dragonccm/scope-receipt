namespace ScopeReceipt;

public static class Cli
{
    private const string Version = "0.1.0";

    private static readonly string Usage = string.Join(Environment.NewLine, new[]
    {
        "ScopeReceipt " + Version + " — a local handoff receipt for code changes.",
        string.Empty,
        "Usage:",
        "  scopereceipt run [--repo PATH] [--config PATH] [--output-dir PATH]",
        "  scopereceipt verify [--repo PATH] --receipt PATH",
        "  scopereceipt --version",
        "  scopereceipt --help",
        string.Empty,
        "Defaults:",
        "  --repo        current directory",
        "  --config      .scopereceipt.json, relative to the repository root",
        "  --output-dir  artifacts/scopereceipt, relative to the repository root",
        "  --receipt     required for verify, relative to the current directory unless absolute",
        string.Empty,
        "Exit codes:",
        "  0  PASS or FRESH",
        "  1  FAIL, STALE, or INVALID receipt",
        "  2  usage, configuration, or repository error"
    });

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        string? currentDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var workingDirectory = currentDirectory ?? Environment.CurrentDirectory;
        try
        {
            if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
            {
                await stdout.WriteLineAsync(Usage);
                return 0;
            }

            if (args[0] is "--version" or "-v")
            {
                await stdout.WriteLineAsync("ScopeReceipt " + Version);
                return 0;
            }

            if (args[0] == "run")
            {
                var options = ParseOptions(args, 1, new HashSet<string>(StringComparer.Ordinal)
                {
                    "--repo", "--config", "--output-dir"
                });
                var repo = options.GetValueOrDefault("--repo", workingDirectory);
                var config = options.GetValueOrDefault("--config", ".scopereceipt.json");
                var output = options.GetValueOrDefault("--output-dir", "artifacts/scopereceipt");
                var outcome = await ScopeReceiptService.RunAsync(repo, config, output, workingDirectory, cancellationToken);
                foreach (var line in outcome.SummaryLines)
                {
                    await stdout.WriteLineAsync(line);
                }

                return outcome.ExitCode;
            }

            if (args[0] == "verify")
            {
                var options = ParseOptions(args, 1, new HashSet<string>(StringComparer.Ordinal)
                {
                    "--repo", "--receipt"
                });
                if (!options.TryGetValue("--receipt", out var receipt))
                {
                    throw new UserErrorException("verify requires --receipt PATH.");
                }

                var repo = options.GetValueOrDefault("--repo", workingDirectory);
                var outcome = await ScopeReceiptService.VerifyAsync(repo, receipt, workingDirectory, cancellationToken);
                await stdout.WriteLineAsync($"{outcome.Status}: {outcome.Message}");
                return outcome.ExitCode;
            }

            throw new UserErrorException($"Unknown command: {args[0]}");
        }
        catch (UserErrorException ex)
        {
            await stderr.WriteLineAsync("error: " + ex.Message);
            return 2;
        }
        catch (OperationCanceledException)
        {
            await stderr.WriteLineAsync("error: operation cancelled.");
            return 2;
        }
        catch (Exception ex)
        {
            await stderr.WriteLineAsync("error: " + ex.Message);
            return 2;
        }
    }

    private static Dictionary<string, string> ParseOptions(
        string[] args,
        int startIndex,
        HashSet<string> allowedOptions)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = startIndex; index < args.Length; index++)
        {
            var option = args[index];
            if (!allowedOptions.Contains(option))
            {
                throw new UserErrorException($"Unknown option: {option}");
            }

            if (index + 1 >= args.Length)
            {
                throw new UserErrorException($"Option {option} requires a value.");
            }

            result[option] = args[++index];
        }

        return result;
    }
}
