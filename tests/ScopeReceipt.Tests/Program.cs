using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ScopeReceipt;

namespace ScopeReceipt.Tests;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var currentDirectory = Environment.CurrentDirectory;
        var tempRoot = Path.Combine(currentDirectory, ".tmp-tests");
        var keepTemp = false;
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == "--temp-root" && index + 1 < args.Length)
            {
                tempRoot = Path.GetFullPath(args[++index], currentDirectory);
            }
            else if (args[index] == "--keep-temp")
            {
                keepTemp = true;
            }
            else
            {
                Console.Error.WriteLine($"Unknown test option: {args[index]}");
                return 2;
            }
        }

        DeleteDirectory(tempRoot);
        Directory.CreateDirectory(tempRoot);
        var tests = new (string Name, Func<string, Task> Body)[]
        {
            ("glob matcher handles *, **, ?, and normalization", _ => TestCases.GlobPatternsAsync()),
            ("in-scope change and passing check", TestCases.HappyPathAsync),
            ("file outside allowedPaths fails", TestCases.OutOfScopeAsync),
            ("nonzero check exit fails and is recorded", TestCases.CheckFailAsync),
            ("missing executable fails cleanly and still writes receipt", TestCases.MissingExecutableAsync),
            ("slow check is killed at timeout", TestCases.TimeoutAsync),
            ("check mutating worktree is detected", TestCases.WorktreeMutationAsync),
            ("verify is fresh then stale after another edit", TestCases.VerifyFreshThenStaleAsync),
            ("invalid config exits 2 without receipt", TestCases.InvalidConfigAsync),
            ("baseRef includes committed branch changes", TestCases.BaseRefCommittedChangeAsync),
        };

        var failed = 0;
        var total = Stopwatch.StartNew();
        foreach (var test in tests)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                await test.Body(tempRoot);
                Console.WriteLine($"PASS  {test.Name} ({watch.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"FAIL  {test.Name} ({watch.ElapsedMilliseconds} ms)");
                Console.WriteLine($"      {ex.GetType().Name}: {ex.Message}");
            }
        }

        total.Stop();
        Console.WriteLine($"RESULT {tests.Length - failed}/{tests.Length} passed in {total.ElapsedMilliseconds} ms");
        if (!keepTemp)
        {
            TryDeleteDirectory(tempRoot);
        }

        return failed == 0 ? 0 : 1;
    }

    private static void TryDeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                DeleteDirectory(path);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 4)
                {
                    return;
                }

                Thread.Sleep(100 * (attempt + 1));
            }
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        // Git marks object files read-only on Windows; clear that before recursive cleanup.
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
        }

        foreach (var directory in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(directory);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(directory, attributes & ~FileAttributes.ReadOnly);
            }
        }

        Directory.Delete(path, recursive: true);
    }
}

internal static class TestCases
{
    public static Task GlobPatternsAsync()
    {
        var srcTree = new GlobMatcher("src/**");
        Check.True(srcTree.IsMatch("src/a.cs"), "src/** should match a direct child");
        Check.True(srcTree.IsMatch("src/nested/deep/b.cs"), "src/** should match deep children");
        Check.False(srcTree.IsMatch("src2/a.cs"), "src/** should not match a sibling prefix");
        Check.False(srcTree.IsMatch("docs/a.cs"), "src/** should not match docs");

        var anyCs = new GlobMatcher("**/*.cs");
        Check.True(anyCs.IsMatch("Program.cs"), "**/*.cs should match root files");
        Check.True(anyCs.IsMatch("src/a.cs"), "**/*.cs should match nested files");
        Check.True(anyCs.IsMatch("src/nested/a.cs"), "**/*.cs should match deeply nested files");
        Check.False(anyCs.IsMatch("src/a.js"), "**/*.cs should reject non-cs files");

        var direct = new GlobMatcher("src/*");
        Check.True(direct.IsMatch("src/a.cs"), "src/* should match one level");
        Check.False(direct.IsMatch("src/nested/a.cs"), "src/* should not cross a slash");

        var single = new GlobMatcher("src/file?.cs");
        Check.True(single.IsMatch("src/file1.cs"), "? should match one character");
        Check.False(single.IsMatch("src/file12.cs"), "? should match exactly one character");
        Check.False(single.IsMatch("src/file/.cs"), "? should not match a slash");

        Check.Equal("src/**/*.cs", new GlobMatcher("./src\\**\\*.cs").Pattern, "pattern normalization");
        Check.Throws<ArgumentException>(() => new GlobMatcher("../outside"), "parent traversal pattern");
        Check.Throws<ArgumentException>(() => new GlobMatcher("/absolute"), "absolute pattern");
        return Task.CompletedTask;
    }

    public static async Task HappyPathAsync(string tempRoot)
    {
        var fixture = TestHelpers.NewRepo(
            tempRoot,
            "happy",
            new[] { new CheckSpec("status", new[] { "git", "status", "--short" }) });
        TestHelpers.Append(fixture.Full("src/app.cs"), "// implemented feature\n");

        var result = await TestHelpers.RunAsync(fixture);
        Check.Equal(0, result.Code, "run exit code");
        Check.Contains("ScopeReceipt: PASS", result.Stdout, "CLI summary");
        Check.Contains("Changed files: 1 (out of scope: 0)", result.Stdout, "CLI changed count");
        Check.True(File.Exists(result.ReceiptPath), "receipt.json should exist");
        Check.True(File.Exists(result.MarkdownPath), "receipt.md should exist");

        using var document = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath));
        var root = document.RootElement;
        Check.Equal("pass", root.GetProperty("overallStatus").GetString(), "overallStatus");
        Check.True(root.GetProperty("workingTreeStable").GetBoolean(), "workingTreeStable");
        Check.Equal("pass", root.GetProperty("scope").GetProperty("status").GetString(), "scope status");
        Check.Equal(
            "src/app.cs",
            string.Join(",", TestHelpers.StringArray(root.GetProperty("scope").GetProperty("changedFiles"))),
            "changedFiles");

        var repository = root.GetProperty("repository");
        Check.True(
            repository.GetProperty("worktreeFingerprint").GetString()!.StartsWith("sha256:", StringComparison.Ordinal),
            "fingerprint prefix");
        Check.Equal(
            repository.GetProperty("worktreeFingerprint").GetString() ?? string.Empty,
            repository.GetProperty("worktreeFingerprintAfterChecks").GetString(),
            "stable fingerprint");
        Check.Equal(
            "artifacts/scopereceipt",
            string.Join(",", TestHelpers.StringArray(repository.GetProperty("excludedFromFingerprint"))),
            "output exclusion");

        var check = root.GetProperty("checks").EnumerateArray().Single();
        Check.Equal("pass", check.GetProperty("status").GetString(), "check status");
        Check.Equal(0, check.GetProperty("exitCode").GetInt32(), "check exit code");
        Check.True(check.GetProperty("durationMs").GetInt64() >= 0, "check duration");
        var markdown = File.ReadAllText(result.MarkdownPath);
        Check.Contains("**Result:** PASS", markdown, "markdown result");
        Check.Contains("src/app.cs", markdown, "markdown changed file");
        Check.Contains("**Status:** PASS", markdown, "markdown scope status");
    }

    public static async Task OutOfScopeAsync(string tempRoot)
    {
        var fixture = TestHelpers.NewRepo(
            tempRoot,
            "out-of-scope",
            new[] { new CheckSpec("status", new[] { "git", "status", "--short" }) });
        TestHelpers.Append(fixture.Full("src/app.cs"), "// allowed edit\n");
        TestHelpers.Write(fixture.Full("notes.txt"), "unexpected file\n");

        var result = await TestHelpers.RunAsync(fixture);
        Check.Equal(1, result.Code, "run exit code");
        using var document = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath));
        var root = document.RootElement;
        Check.Equal("fail", root.GetProperty("overallStatus").GetString(), "overallStatus");
        Check.Equal("fail", root.GetProperty("scope").GetProperty("status").GetString(), "scope status");
        Check.Equal(
            "notes.txt",
            string.Join(",", TestHelpers.StringArray(root.GetProperty("scope").GetProperty("outOfScope"))),
            "outOfScope");
        Check.True(
            root.GetProperty("checks").EnumerateArray().Single().GetProperty("status").GetString() == "pass",
            "checks still run when scope fails");
        var reasons = string.Join(" | ", TestHelpers.StringArray(root.GetProperty("failureReasons")));
        Check.Contains("out-of-scope files: notes.txt", reasons, "failure reason");
        Check.Contains("out of scope: 1", result.Stdout, "CLI summary");
    }

    public static async Task CheckFailAsync(string tempRoot)
    {
        var fixture = TestHelpers.NewRepo(
            tempRoot,
            "check-fail",
            new[]
            {
                new CheckSpec("must-pass", new[] { "git", "rev-parse", "--verify", "missing-scope-receipt-ref" })
            });
        TestHelpers.Append(fixture.Full("src/app.cs"), "// edit\n");

        var result = await TestHelpers.RunAsync(fixture);
        Check.Equal(1, result.Code, "run exit code");
        using var document = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath));
        var root = document.RootElement;
        var check = root.GetProperty("checks").EnumerateArray().Single();
        Check.Equal("fail", root.GetProperty("overallStatus").GetString(), "overallStatus");
        Check.Equal("fail", check.GetProperty("status").GetString(), "check status");
        Check.True(check.GetProperty("exitCode").GetInt32() != 0, "nonzero check exit code stored");
        Check.False(string.IsNullOrWhiteSpace(check.GetProperty("stderr").GetString()), "stderr stored");
        var reasons = string.Join(" | ", TestHelpers.StringArray(root.GetProperty("failureReasons")));
        Check.Contains("check 'must-pass' exited with code", reasons, "failure reason");
    }

    public static async Task MissingExecutableAsync(string tempRoot)
    {
        var fixture = TestHelpers.NewRepo(
            tempRoot,
            "missing-command",
            new[]
            {
                new CheckSpec("ghost", new[] { "scope-receipt-command-does-not-exist-9f3c" })
            });
        TestHelpers.Append(fixture.Full("src/app.cs"), "// edit\n");

        var result = await TestHelpers.RunAsync(fixture);
        Check.Equal(1, result.Code, "run exit code");
        Check.True(File.Exists(result.ReceiptPath), "receipt still written");
        using var document = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath));
        var root = document.RootElement;
        var check = root.GetProperty("checks").EnumerateArray().Single();
        Check.Equal("fail", root.GetProperty("overallStatus").GetString(), "overallStatus");
        Check.Equal("fail", check.GetProperty("status").GetString(), "check status");
        Check.Equal(JsonValueKind.Null, check.GetProperty("exitCode").ValueKind, "exitCode is null");
        Check.False(string.IsNullOrWhiteSpace(check.GetProperty("error").GetString()), "error stored");
        var reasons = string.Join(" | ", TestHelpers.StringArray(root.GetProperty("failureReasons")));
        Check.Contains("failed to start", reasons, "failure reason");
    }

    public static async Task TimeoutAsync(string tempRoot)
    {
        var command = OperatingSystem.IsWindows()
            ? new[] { "powershell", "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 5" }
            : new[] { "sh", "-c", "sleep 5" };
        var fixture = TestHelpers.NewRepo(
            tempRoot,
            "timeout",
            new[] { new CheckSpec("slow", command, TimeoutSeconds: 1) });
        TestHelpers.Append(fixture.Full("src/app.cs"), "// edit\n");

        var watch = Stopwatch.StartNew();
        var result = await TestHelpers.RunAsync(fixture);
        watch.Stop();
        Check.Equal(1, result.Code, "run exit code");
        Check.True(watch.ElapsedMilliseconds < 6000, $"timeout should stop the check early (took {watch.ElapsedMilliseconds} ms)");
        using var document = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath));
        var root = document.RootElement;
        var check = root.GetProperty("checks").EnumerateArray().Single();
        Check.Equal("fail", root.GetProperty("overallStatus").GetString(), "overallStatus");
        Check.Equal("timeout", check.GetProperty("status").GetString(), "check status");
        Check.Equal(JsonValueKind.Null, check.GetProperty("exitCode").ValueKind, "exitCode is null");
        var reasons = string.Join(" | ", TestHelpers.StringArray(root.GetProperty("failureReasons")));
        Check.Contains("timed out after 1s", reasons, "failure reason");
    }

    public static async Task WorktreeMutationAsync(string tempRoot)
    {
        var fixture = TestHelpers.NewRepo(
            tempRoot,
            "mutation",
            new[] { new CheckSpec("clean", new[] { "git", "clean", "-f" }) });
        TestHelpers.Append(fixture.Full("src/app.cs"), "// edit\n");
        TestHelpers.Write(fixture.Full("src/extra.tmp"), "temporary\n");

        var result = await TestHelpers.RunAsync(fixture);
        Check.Equal(1, result.Code, "run exit code");
        using var document = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath));
        var root = document.RootElement;
        Check.Equal("fail", root.GetProperty("overallStatus").GetString(), "overallStatus");
        Check.False(root.GetProperty("workingTreeStable").GetBoolean(), "workingTreeStable");
        var repository = root.GetProperty("repository");
        Check.True(
            repository.GetProperty("worktreeFingerprint").GetString() !=
            repository.GetProperty("worktreeFingerprintAfterChecks").GetString(),
            "fingerprints should differ");
        Check.Equal("pass", root.GetProperty("checks").EnumerateArray().Single().GetProperty("status").GetString(), "check status");
        var reasons = string.Join(" | ", TestHelpers.StringArray(root.GetProperty("failureReasons")));
        Check.Contains("working tree changed while checks were running", reasons, "failure reason");
        Check.Contains("src/extra.tmp", string.Join(",", TestHelpers.StringArray(root.GetProperty("scope").GetProperty("changedFiles"))), "pre-check changed files");
        Check.False(File.Exists(fixture.Full("src/extra.tmp")), "check removed untracked file");
    }

    public static async Task VerifyFreshThenStaleAsync(string tempRoot)
    {
        var fixture = TestHelpers.NewRepo(
            tempRoot,
            "verify",
            new[] { new CheckSpec("status", new[] { "git", "status", "--short" }) });
        TestHelpers.Append(fixture.Full("src/app.cs"), "// first edit\n");
        var run = await TestHelpers.RunAsync(fixture);
        Check.Equal(0, run.Code, "run exit code");

        var fresh = await TestHelpers.VerifyAsync(fixture, run.ReceiptPath);
        Check.Equal(0, fresh.Code, "fresh verify exit code");
        Check.Contains("FRESH:", fresh.Stdout, "fresh verify output");

        TestHelpers.Append(fixture.Full("src/app.cs"), "// second edit after receipt\n");
        var stale = await TestHelpers.VerifyAsync(fixture, run.ReceiptPath);
        Check.Equal(1, stale.Code, "stale verify exit code");
        Check.Contains("STALE:", stale.Stdout, "stale verify output");
    }

    public static async Task InvalidConfigAsync(string tempRoot)
    {
        var fixture = TestHelpers.NewRepo(
            tempRoot,
            "invalid-config",
            new[] { new CheckSpec("status", new[] { "git", "status", "--short" }) });
        TestHelpers.Write(
            fixture.Full(".scopereceipt.json"),
            "{\n  \"task\": \"missing checks\",\n  \"allowedPaths\": [\"src/**\"],\n  \"checks\": []\n}\n");

        var result = await TestHelpers.RunAsync(fixture);
        Check.Equal(2, result.Code, "invalid config exit code");
        Check.Contains("checks", result.Stderr, "configuration error");
        Check.False(File.Exists(result.ReceiptPath), "no receipt for configuration error");
    }

    public static async Task BaseRefCommittedChangeAsync(string tempRoot)
    {
        var fixture = TestHelpers.NewRepo(
            tempRoot,
            "base-ref",
            new[] { new CheckSpec("status", new[] { "git", "status", "--short" }) },
            baseRef: "base-point");
        fixture.Git("tag", "base-point");
        TestHelpers.Append(fixture.Full("src/app.cs"), "// committed feature work\n");
        fixture.Git("add", "src/app.cs");
        fixture.Git("commit", "-q", "-m", "committed feature");

        var result = await TestHelpers.RunAsync(fixture);
        Check.Equal(0, result.Code, "run exit code");
        using var document = JsonDocument.Parse(File.ReadAllText(result.ReceiptPath));
        var root = document.RootElement;
        Check.Equal("pass", root.GetProperty("overallStatus").GetString(), "overallStatus");
        Check.Equal(
            "src/app.cs",
            string.Join(",", TestHelpers.StringArray(root.GetProperty("scope").GetProperty("changedFiles"))),
            "committed file in scope");
        var repository = root.GetProperty("repository");
        Check.Equal("base-point", repository.GetProperty("baseRef").GetString(), "baseRef recorded");
        Check.True(
            repository.GetProperty("baseCommit").GetString() != repository.GetProperty("head").GetString(),
            "base commit should be the merge-base, not the new HEAD");
    }
}

internal sealed record CheckSpec(string Name, string[] Command, int TimeoutSeconds = 120);

internal sealed record CliCapture(int Code, string Stdout, string Stderr, string ReceiptPath = "", string MarkdownPath = "");

internal sealed class Fixture
{
    public string Root { get; }

    public Fixture(string tempRoot, string name)
    {
        Root = Path.Combine(tempRoot, name);
        Directory.CreateDirectory(Root);
        Git("init", "-q");
        Git("config", "user.name", "ScopeReceipt Tests");
        Git("config", "user.email", "scope-receipt-tests@example.invalid");
        Git("config", "commit.gpgsign", "false");
        Git("config", "core.autocrlf", "false");
    }

    public string Full(string relativePath)
    {
        return Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    public void Git(params string[] arguments)
    {
        var result = TestHelpers.RunProcess("git", new[] { "-C", Root }.Concat(arguments).ToArray(), Root);
        if (result.Code != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed ({result.Code}): {result.Stdout} {result.Stderr}");
        }
    }
}

internal static class TestHelpers
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static Fixture NewRepo(string tempRoot, string name, CheckSpec[] checks, string? baseRef = null)
    {
        var fixture = new Fixture(tempRoot, name);
        Write(fixture.Full("src/app.cs"), "public static class App { public static int Answer => 42; }\n");
        WriteConfig(fixture, "Test task", new[] { "src/**", "tests/**" }, checks, baseRef);
        fixture.Git("add", "-A");
        fixture.Git("commit", "-q", "-m", "initial fixture");
        return fixture;
    }

    public static void WriteConfig(
        Fixture fixture,
        string task,
        string[] allowedPaths,
        CheckSpec[] checks,
        string? baseRef = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["task"] = task,
            ["allowedPaths"] = allowedPaths,
            ["checks"] = checks.Select(check => new Dictionary<string, object?>
            {
                ["name"] = check.Name,
                ["command"] = check.Command,
                ["timeoutSeconds"] = check.TimeoutSeconds
            }).ToArray()
        };
        if (baseRef is not null)
        {
            payload["baseRef"] = baseRef;
        }

        Write(fixture.Full(".scopereceipt.json"), JsonSerializer.Serialize(payload) + "\n");
    }

    public static void Write(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content, Utf8NoBom);
    }

    public static void Append(string path, string content)
    {
        File.AppendAllText(path, content, Utf8NoBom);
    }

    public static async Task<CliCapture> RunAsync(Fixture fixture)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var args = new[]
        {
            "run",
            "--repo", fixture.Root,
            "--config", ".scopereceipt.json",
            "--output-dir", "artifacts/scopereceipt"
        };
        var code = await Cli.RunAsync(args, stdout, stderr, fixture.Root);
        return new CliCapture(
            code,
            stdout.ToString(),
            stderr.ToString(),
            fixture.Full("artifacts/scopereceipt/receipt.json"),
            fixture.Full("artifacts/scopereceipt/receipt.md"));
    }

    public static async Task<CliCapture> VerifyAsync(Fixture fixture, string receiptPath)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var args = new[] { "verify", "--repo", fixture.Root, "--receipt", receiptPath };
        var code = await Cli.RunAsync(args, stdout, stderr, fixture.Root);
        return new CliCapture(code, stdout.ToString(), stderr.ToString());
    }

    public static string[] StringArray(JsonElement element)
    {
        return element.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();
    }

    public static ProcessCapture RunProcess(string executable, string[] arguments, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {executable}");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return new ProcessCapture(process.ExitCode, stdout, stderr);
    }
}

internal sealed record ProcessCapture(int Code, string Stdout, string Stderr);

internal static class Check
{
    public static void True(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Assertion failed: " + label);
        }
    }

    public static void False(bool condition, string label)
    {
        True(!condition, label);
    }

    public static void Equal(int expected, int actual, string label)
    {
        if (expected != actual)
        {
            throw new InvalidOperationException($"Assertion failed: {label}: expected {expected}, got {actual}");
        }
    }

    public static void Equal(string expected, string? actual, string label)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Assertion failed: {label}: expected '{expected}', got '{actual ?? "<null>"}'");
        }
    }

    public static void Equal(JsonValueKind expected, JsonValueKind actual, string label)
    {
        if (expected != actual)
        {
            throw new InvalidOperationException($"Assertion failed: {label}: expected {expected}, got {actual}");
        }
    }

    public static void Contains(string expectedSubstring, string? actual, string label)
    {
        if (actual is null || !actual.Contains(expectedSubstring, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Assertion failed: {label}: missing '{expectedSubstring}' in '{actual ?? "<null>"}'");
        }
    }

    public static void Throws<TException>(Action action, string label) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Assertion failed: {label}: expected {typeof(TException).Name}");
    }
}
