namespace ScopeReceipt;

public sealed class ScopeConfig
{
    public string? Task { get; init; }
    public string? BaseRef { get; init; }
    public List<string>? AllowedPaths { get; init; }
    public List<CheckDefinition>? Checks { get; init; }
}

public sealed class CheckDefinition
{
    public string? Name { get; init; }
    public List<string>? Command { get; init; }
    public int TimeoutSeconds { get; init; } = 120;
}

public sealed record ValidatedCheck(string Name, IReadOnlyList<string> Command, int TimeoutSeconds);

public sealed record ValidatedConfig(
    string Task,
    string? BaseRef,
    IReadOnlyList<GlobMatcher> AllowedMatchers,
    IReadOnlyList<ValidatedCheck> Checks);

public sealed class ReceiptDocument
{
    public int SchemaVersion { get; init; } = 1;
    public string Tool { get; init; } = "ScopeReceipt";
    public string ToolVersion { get; init; } = "0.1.0";
    public DateTimeOffset GeneratedAt { get; init; }
    public string Task { get; init; } = string.Empty;
    public string OverallStatus { get; init; } = "fail";
    public List<string> FailureReasons { get; init; } = new();
    public bool WorkingTreeStable { get; init; }
    public RepositoryEvidence Repository { get; init; } = new();
    public ScopeEvidence Scope { get; init; } = new();
    public List<CheckEvidence> Checks { get; init; } = new();
}

public sealed class RepositoryEvidence
{
    public string Head { get; init; } = string.Empty;
    public string Branch { get; init; } = string.Empty;
    public string BaseRef { get; init; } = "HEAD";
    public string BaseCommit { get; init; } = string.Empty;
    public string WorktreeFingerprint { get; init; } = string.Empty;
    public string WorktreeFingerprintAfterChecks { get; init; } = string.Empty;
    public List<string> ExcludedFromFingerprint { get; init; } = new();
}

public sealed class ScopeEvidence
{
    public List<string> AllowedPaths { get; init; } = new();
    public List<string> ChangedFiles { get; init; } = new();
    public List<string> OutOfScope { get; init; } = new();
    public string Status { get; init; } = "fail";
}

public sealed class CheckEvidence
{
    public string Name { get; init; } = string.Empty;
    public List<string> Command { get; init; } = new();
    public string Status { get; init; } = "fail";
    public int? ExitCode { get; init; }
    public long DurationMs { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public string Stdout { get; init; } = string.Empty;
    public string Stderr { get; init; } = string.Empty;
    public bool StdoutTruncated { get; init; }
    public bool StderrTruncated { get; init; }
    public string? Error { get; init; }
}

public sealed record RunOutcome(
    ReceiptDocument Receipt,
    string ReceiptPath,
    string MarkdownPath,
    int ExitCode,
    IReadOnlyList<string> SummaryLines);

public sealed record VerifyOutcome(string Status, string Message, int ExitCode);
