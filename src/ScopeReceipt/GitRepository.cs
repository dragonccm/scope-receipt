using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace ScopeReceipt;

internal sealed class GitRepository
{
    public string Root { get; }
    public string Head { get; }
    public string Branch { get; }
    public string BaseRef { get; }
    public string BaseCommit { get; }

    private GitRepository(string root, string head, string branch, string baseRef, string baseCommit)
    {
        Root = root;
        Head = head;
        Branch = branch;
        BaseRef = baseRef;
        BaseCommit = baseCommit;
    }

    public static async Task<string> GetRootAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(repositoryPath))
        {
            throw new UserErrorException($"Repository directory not found: {repositoryPath}");
        }

        var result = await RunGitAtPathAsync(
            repositoryPath,
            new[] { "rev-parse", "--show-toplevel" },
            cancellationToken);
        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.Stderr) ? string.Empty : $": {result.Stderr.Trim()}";
            throw new UserErrorException($"Not a Git repository: {repositoryPath}{detail}");
        }

        var root = result.Stdout.Trim();
        if (root.Length == 0)
        {
            throw new UserErrorException($"Git returned an empty repository root for: {repositoryPath}");
        }

        return Path.GetFullPath(root);
    }

    public static async Task<GitRepository> OpenAsync(string root, string? requestedBaseRef, CancellationToken cancellationToken)
    {
        var head = await GitAsync(root, new[] { "rev-parse", "--verify", "HEAD^{commit}" }, cancellationToken);
        if (head.ExitCode != 0)
        {
            throw new UserErrorException($"Repository has no valid HEAD commit: {root}");
        }

        var branchResult = await GitAsync(root, new[] { "rev-parse", "--abbrev-ref", "HEAD" }, cancellationToken);
        var branch = branchResult.ExitCode == 0 && !string.IsNullOrWhiteSpace(branchResult.Stdout)
            ? branchResult.Stdout.Trim()
            : "UNKNOWN";

        var baseRef = string.IsNullOrWhiteSpace(requestedBaseRef) ? "HEAD" : requestedBaseRef.Trim();
        var baseResult = await GitAsync(root, new[] { "rev-parse", "--verify", $"{baseRef}^{{commit}}" }, cancellationToken);
        if (baseResult.ExitCode != 0)
        {
            throw new UserErrorException($"baseRef '{baseRef}' does not resolve to a commit.");
        }

        var mergeBaseResult = await GitAsync(root, new[] { "merge-base", baseResult.Stdout.Trim(), head.Stdout.Trim() }, cancellationToken);
        if (mergeBaseResult.ExitCode != 0)
        {
            throw new UserErrorException($"baseRef '{baseRef}' has no common ancestor with HEAD.");
        }

        return new GitRepository(
            root,
            head.Stdout.Trim(),
            branch,
            baseRef,
            mergeBaseResult.Stdout.Trim());
    }

    public async Task<List<string>> GetChangedFilesAsync(
        string baseCommit,
        IReadOnlyList<string> excludedPrefixes,
        CancellationToken cancellationToken)
    {
        var diff = await GitAsync(
            Root,
            new[] { "diff", "--name-only", "--no-renames", "-z", baseCommit, "--" },
            cancellationToken);
        EnsureSuccess(diff, "Could not list changed files");

        var untracked = await GitAsync(
            Root,
            new[] { "ls-files", "--others", "--exclude-standard", "-z" },
            cancellationToken);
        EnsureSuccess(untracked, "Could not list untracked files");

        var paths = new HashSet<string>(StringComparer.Ordinal);
        AddNulSeparatedPaths(diff.Stdout, paths, excludedPrefixes);
        AddNulSeparatedPaths(untracked.Stdout, paths, excludedPrefixes);
        return paths.OrderBy(path => path, StringComparer.Ordinal).ToList();
    }

    public async Task<string> ComputeWorktreeFingerprintAsync(
        string head,
        IReadOnlyList<string> excludedPrefixes,
        CancellationToken cancellationToken)
    {
        var tracked = await GitAsync(Root, new[] { "ls-files", "--cached", "-z" }, cancellationToken);
        EnsureSuccess(tracked, "Could not list tracked files");

        var untracked = await GitAsync(
            Root,
            new[] { "ls-files", "--others", "--exclude-standard", "-z" },
            cancellationToken);
        EnsureSuccess(untracked, "Could not list untracked files");

        var paths = new HashSet<string>(StringComparer.Ordinal);
        AddNulSeparatedPaths(tracked.Stdout, paths, excludedPrefixes);
        AddNulSeparatedPaths(untracked.Stdout, paths, excludedPrefixes);

        using var aggregate = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendText(aggregate, "ScopeReceiptWorktreeV1\0");
        AppendText(aggregate, head);
        AppendText(aggregate, "\0");

        foreach (var relativePath in paths.OrderBy(path => path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullPath = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(fullPath))
            {
                await using var stream = new FileStream(
                    fullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 81_920,
                    useAsync: true);
                var fileHash = await SHA256.HashDataAsync(stream, cancellationToken);
                AppendText(aggregate, "F\0");
                AppendText(aggregate, relativePath);
                AppendText(aggregate, "\0");
                AppendText(aggregate, Convert.ToHexString(fileHash).ToLowerInvariant());
                AppendText(aggregate, "\0");
            }
            else if (Directory.Exists(fullPath))
            {
                // Gitlinks/submodules are recorded by path. Their nested contents are outside this MVP.
                AppendText(aggregate, "D\0");
                AppendText(aggregate, relativePath);
                AppendText(aggregate, "\0");
            }
            else
            {
                AppendText(aggregate, "M\0");
                AppendText(aggregate, relativePath);
                AppendText(aggregate, "\0");
            }
        }

        var fingerprint = Convert.ToHexString(aggregate.GetHashAndReset()).ToLowerInvariant();
        return "sha256:" + fingerprint;
    }

    private static void AddNulSeparatedPaths(
        string output,
        HashSet<string> target,
        IReadOnlyList<string> excludedPrefixes)
    {
        foreach (var rawPath in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var path = rawPath.Replace('\\', '/');
            if (!IsExcluded(path, excludedPrefixes))
            {
                target.Add(path);
            }
        }
    }

    private static bool IsExcluded(string relativePath, IReadOnlyList<string> excludedPrefixes)
    {
        foreach (var prefix in excludedPrefixes)
        {
            if (relativePath.Equals(prefix, StringComparison.Ordinal) ||
                relativePath.StartsWith(prefix + "/", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void AppendText(IncrementalHash hash, string text)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(text));
    }

    private static void EnsureSuccess(GitCommandResult result, string context)
    {
        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.Stderr) ? $"exit code {result.ExitCode}" : result.Stderr.Trim();
            throw new UserErrorException($"{context}: {detail}");
        }
    }

    private static Task<GitCommandResult> GitAsync(
        string root,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var allArguments = new List<string>(arguments.Count + 2) { "-C", root };
        allArguments.AddRange(arguments);
        return RunGitCoreAsync(allArguments, cancellationToken);
    }

    private static Task<GitCommandResult> RunGitAtPathAsync(
        string repositoryPath,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var allArguments = new List<string>(arguments.Count + 2) { "-C", repositoryPath };
        allArguments.AddRange(arguments);
        return RunGitCoreAsync(allArguments, cancellationToken);
    }

    private static async Task<GitCommandResult> RunGitCoreAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "git",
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

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new UserErrorException("Could not start git.");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            throw new UserErrorException($"Could not start git: {ex.Message}", ex);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(cancellationToken);
        return new GitCommandResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    private sealed record GitCommandResult(int ExitCode, string Stdout, string Stderr);
}
