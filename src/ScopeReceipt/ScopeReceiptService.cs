namespace ScopeReceipt;

public static class ScopeReceiptService
{
    public const string ToolVersion = "0.1.0";

    public static async Task<RunOutcome> RunAsync(
        string repositoryArgument,
        string configArgument,
        string outputArgument,
        string currentDirectory,
        CancellationToken cancellationToken = default)
    {
        var repositoryInput = Path.GetFullPath(repositoryArgument, currentDirectory);
        var root = await GitRepository.GetRootAsync(repositoryInput, cancellationToken);
        var configPath = Path.IsPathRooted(configArgument)
            ? Path.GetFullPath(configArgument)
            : Path.GetFullPath(configArgument, root);
        var config = await ConfigLoader.LoadAsync(configPath, cancellationToken);
        var git = await GitRepository.OpenAsync(root, config.BaseRef, cancellationToken);

        var outputDirectory = Path.IsPathRooted(outputArgument)
            ? Path.GetFullPath(outputArgument)
            : Path.GetFullPath(outputArgument, root);
        var excludedPrefix = GetExcludedPrefix(root, outputDirectory);
        var exclusions = excludedPrefix is null
            ? Array.Empty<string>()
            : new[] { excludedPrefix };

        var changedFiles = await git.GetChangedFilesAsync(git.BaseCommit, exclusions, cancellationToken);
        var outOfScope = changedFiles
            .Where(path => !config.AllowedMatchers.Any(matcher => matcher.IsMatch(path)))
            .ToList();
        var scopeStatus = outOfScope.Count == 0 ? "pass" : "fail";

        var fingerprintBefore = await git.ComputeWorktreeFingerprintAsync(git.Head, exclusions, cancellationToken);
        var checks = new List<CheckEvidence>();
        foreach (var check in config.Checks)
        {
            checks.Add(await CheckRunner.RunAsync(check, root, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
        }

        var fingerprintAfter = await git.ComputeWorktreeFingerprintAsync(git.Head, exclusions, cancellationToken);
        var workingTreeStable = fingerprintBefore.Equals(fingerprintAfter, StringComparison.Ordinal);

        var failures = new List<string>();
        if (outOfScope.Count > 0)
        {
            failures.Add("out-of-scope files: " + string.Join(", ", outOfScope));
        }

        foreach (var check in checks.Where(check => check.Status != "pass"))
        {
            if (check.Status == "timeout")
            {
                var configured = config.Checks.First(item => item.Name.Equals(check.Name, StringComparison.Ordinal));
                failures.Add($"check '{check.Name}' timed out after {configured.TimeoutSeconds}s");
            }
            else if (check.ExitCode.HasValue)
            {
                failures.Add($"check '{check.Name}' exited with code {check.ExitCode.Value}");
            }
            else
            {
                failures.Add($"check '{check.Name}' failed to start: {check.Error ?? "unknown error"}");
            }
        }

        if (!workingTreeStable)
        {
            failures.Add("working tree changed while checks were running");
        }

        var overallStatus = failures.Count == 0 ? "pass" : "fail";
        var receipt = new ReceiptDocument
        {
            SchemaVersion = 1,
            Tool = "ScopeReceipt",
            ToolVersion = ToolVersion,
            GeneratedAt = DateTimeOffset.UtcNow,
            Task = config.Task,
            OverallStatus = overallStatus,
            FailureReasons = failures,
            WorkingTreeStable = workingTreeStable,
            Repository = new RepositoryEvidence
            {
                Head = git.Head,
                Branch = git.Branch,
                BaseRef = git.BaseRef,
                BaseCommit = git.BaseCommit,
                WorktreeFingerprint = fingerprintBefore,
                WorktreeFingerprintAfterChecks = fingerprintAfter,
                ExcludedFromFingerprint = exclusions.ToList()
            },
            Scope = new ScopeEvidence
            {
                AllowedPaths = config.AllowedMatchers.Select(matcher => matcher.Pattern).ToList(),
                ChangedFiles = changedFiles,
                OutOfScope = outOfScope,
                Status = scopeStatus
            },
            Checks = checks
        };

        var jsonPath = Path.Combine(outputDirectory, "receipt.json");
        var markdownPath = Path.Combine(outputDirectory, "receipt.md");
        await ReceiptWriter.WriteAsync(receipt, outputDirectory, jsonPath, markdownPath, cancellationToken);

        var exitCode = overallStatus == "pass" ? 0 : 1;
        var passed = checks.Count(check => check.Status == "pass");
        var failed = checks.Count(check => check.Status == "fail");
        var timedOut = checks.Count(check => check.Status == "timeout");
        var summary = new List<string>
        {
            $"ScopeReceipt: {overallStatus.ToUpperInvariant()}",
            $"Changed files: {changedFiles.Count} (out of scope: {outOfScope.Count})",
            $"Checks: {passed} passed, {failed} failed, {timedOut} timed out",
            $"Working tree stable: {(workingTreeStable ? "yes" : "no")}",
            $"Receipt: {jsonPath}",
            $"Report: {markdownPath}"
        };
        summary.AddRange(failures.Select(reason => $"Failure: {reason}"));

        return new RunOutcome(receipt, jsonPath, markdownPath, exitCode, summary);
    }

    public static async Task<VerifyOutcome> VerifyAsync(
        string repositoryArgument,
        string receiptArgument,
        string currentDirectory,
        CancellationToken cancellationToken = default)
    {
        var repositoryInput = Path.GetFullPath(repositoryArgument, currentDirectory);
        var root = await GitRepository.GetRootAsync(repositoryInput, cancellationToken);
        var receiptPath = Path.IsPathRooted(receiptArgument)
            ? Path.GetFullPath(receiptArgument)
            : Path.GetFullPath(receiptArgument, currentDirectory);
        var receipt = await ReceiptWriter.ReadAsync(receiptPath, cancellationToken);
        if (receipt.SchemaVersion != 1)
        {
            throw new UserErrorException($"Unsupported receipt schemaVersion: {receipt.SchemaVersion}");
        }

        if (receipt.Repository is null || string.IsNullOrWhiteSpace(receipt.Repository.WorktreeFingerprint))
        {
            throw new UserErrorException("Receipt is missing repository.worktreeFingerprint.");
        }

        var exclusions = ValidateExclusionPrefixes(receipt.Repository.ExcludedFromFingerprint);
        var git = await GitRepository.OpenAsync(root, null, cancellationToken);
        var actual = await git.ComputeWorktreeFingerprintAsync(git.Head, exclusions, cancellationToken);

        if (!actual.Equals(receipt.Repository.WorktreeFingerprint, StringComparison.Ordinal))
        {
            return new VerifyOutcome("STALE", "working tree or HEAD differs from the receipt", 1);
        }

        if (!receipt.OverallStatus.Equals("pass", StringComparison.Ordinal) || !receipt.WorkingTreeStable)
        {
            return new VerifyOutcome("INVALID", "receipt status is not pass or its working tree was not stable", 1);
        }

        return new VerifyOutcome("FRESH", "receipt matches the current HEAD and worktree", 0);
    }

    private static string? GetExcludedPrefix(string root, string outputDirectory)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var normalizedOutput = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        var relative = Path.GetRelativePath(normalizedRoot, normalizedOutput);
        if (relative.Equals(".", StringComparison.Ordinal))
        {
            throw new UserErrorException("--output-dir must be a subdirectory, not the repository root.");
        }

        relative = relative.Replace('\\', '/');
        if (relative.Equals("..", StringComparison.Ordinal) ||
            relative.StartsWith("../", StringComparison.Ordinal) ||
            Path.IsPathRooted(relative))
        {
            return null;
        }

        return relative.TrimEnd('/');
    }

    private static List<string> ValidateExclusionPrefixes(IEnumerable<string>? source)
    {
        var result = new List<string>();
        if (source is null)
        {
            return result;
        }

        foreach (var rawPrefix in source)
        {
            if (string.IsNullOrWhiteSpace(rawPrefix))
            {
                throw new UserErrorException("Receipt contains an empty excludedFromFingerprint path.");
            }

            var prefix = rawPrefix.Replace('\\', '/').TrimEnd('/');
            var segments = prefix.Split('/');
            if (prefix.StartsWith("/", StringComparison.Ordinal) ||
                prefix.Contains(':') ||
                segments.Any(segment => segment is "" or "." or ".."))
            {
                throw new UserErrorException($"Receipt contains an invalid excludedFromFingerprint path: '{rawPrefix}'.");
            }

            if (!result.Contains(prefix, StringComparer.Ordinal))
            {
                result.Add(prefix);
            }
        }

        return result;
    }
}
