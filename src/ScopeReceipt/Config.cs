using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScopeReceipt;

internal static class ConfigLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static async Task<ValidatedConfig> LoadAsync(string configPath, CancellationToken cancellationToken)
    {
        if (!File.Exists(configPath))
        {
            throw new UserErrorException($"Config file not found: {configPath}");
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(configPath, cancellationToken);
        }
        catch (IOException ex)
        {
            throw new UserErrorException($"Could not read config '{configPath}': {ex.Message}", ex);
        }

        ScopeConfig? raw;
        try
        {
            raw = JsonSerializer.Deserialize<ScopeConfig>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new UserErrorException($"Invalid config JSON: {ex.Message}", ex);
        }

        if (raw is null)
        {
            throw new UserErrorException("Config JSON must be an object.");
        }

        var task = raw.Task?.Trim();
        if (string.IsNullOrWhiteSpace(task))
        {
            throw new UserErrorException("Config field 'task' must be a non-empty string.");
        }

        string? baseRef = null;
        if (raw.BaseRef is not null)
        {
            baseRef = raw.BaseRef.Trim();
            if (baseRef.Length == 0)
            {
                throw new UserErrorException("Config field 'baseRef' must not be blank when present.");
            }
        }

        if (raw.AllowedPaths is null || raw.AllowedPaths.Count == 0)
        {
            throw new UserErrorException("Config field 'allowedPaths' must contain at least one pattern.");
        }

        var matchers = new List<GlobMatcher>();
        var seenPatterns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawPattern in raw.AllowedPaths)
        {
            if (rawPattern is null)
            {
                throw new UserErrorException("Config field 'allowedPaths' must contain only strings.");
            }

            try
            {
                var matcher = new GlobMatcher(rawPattern);
                if (seenPatterns.Add(matcher.Pattern))
                {
                    matchers.Add(matcher);
                }
            }
            catch (ArgumentException ex)
            {
                throw new UserErrorException($"Invalid allowedPaths pattern: {ex.Message}", ex);
            }
        }

        if (raw.Checks is null || raw.Checks.Count == 0)
        {
            throw new UserErrorException("Config field 'checks' must contain at least one check.");
        }

        var checks = new List<ValidatedCheck>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawCheck in raw.Checks)
        {
            if (rawCheck is null)
            {
                throw new UserErrorException("Config field 'checks' must contain objects.");
            }

            var name = rawCheck.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new UserErrorException("Every check must have a non-empty 'name'.");
            }

            if (!seenNames.Add(name))
            {
                throw new UserErrorException($"Duplicate check name: '{name}'.");
            }

            if (rawCheck.Command is null || rawCheck.Command.Count == 0)
            {
                throw new UserErrorException($"Check '{name}' must have a non-empty 'command' array.");
            }

            if (rawCheck.Command.Any(argument => argument is null))
            {
                throw new UserErrorException($"Check '{name}' contains a null command argument.");
            }

            if (string.IsNullOrWhiteSpace(rawCheck.Command[0]))
            {
                throw new UserErrorException($"Check '{name}' has a blank executable name.");
            }

            if (rawCheck.TimeoutSeconds <= 0 || rawCheck.TimeoutSeconds > 86_400)
            {
                throw new UserErrorException($"Check '{name}' timeoutSeconds must be between 1 and 86400.");
            }

            checks.Add(new ValidatedCheck(name, rawCheck.Command.ToArray(), rawCheck.TimeoutSeconds));
        }

        return new ValidatedConfig(task, baseRef, matchers, checks);
    }
}
