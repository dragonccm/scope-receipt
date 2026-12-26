using System.Text;
using System.Text.RegularExpressions;

namespace ScopeReceipt;

public sealed class GlobMatcher
{
    private readonly Regex _regex;

    public string Pattern { get; }

    public GlobMatcher(string pattern)
    {
        Pattern = NormalizePattern(pattern);
        _regex = new Regex(
            "^" + Translate(Pattern) + "$",
            RegexOptions.CultureInvariant | RegexOptions.Singleline,
            TimeSpan.FromSeconds(2));
    }

    public bool IsMatch(string relativePath)
    {
        return _regex.IsMatch(relativePath.Replace('\\', '/'));
    }

    public static string NormalizePattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            throw new ArgumentException("Allowed path pattern must not be blank.");
        }

        var normalized = pattern.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        if (normalized.StartsWith("/", StringComparison.Ordinal) || normalized.Contains(':'))
        {
            throw new ArgumentException($"Allowed path pattern must be repository-relative: '{pattern}'.");
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment => segment is "." or ".."))
        {
            throw new ArgumentException($"Allowed path pattern contains an invalid segment: '{pattern}'.");
        }

        return string.Join('/', segments);
    }

    private static string Translate(string pattern)
    {
        var result = new StringBuilder();
        for (var index = 0; index < pattern.Length; index++)
        {
            var current = pattern[index];
            if (current == '*')
            {
                if (index + 1 < pattern.Length && pattern[index + 1] == '*')
                {
                    while (index + 1 < pattern.Length && pattern[index + 1] == '*')
                    {
                        index++;
                    }

                    if (index + 1 < pattern.Length && pattern[index + 1] == '/')
                    {
                        result.Append("(?:.*/)?");
                        index++;
                    }
                    else
                    {
                        result.Append(".*");
                    }
                }
                else
                {
                    result.Append("[^/]*");
                }
            }
            else if (current == '?')
            {
                result.Append("[^/]");
            }
            else
            {
                result.Append(Regex.Escape(current.ToString()));
            }
        }

        return result.ToString();
    }
}
