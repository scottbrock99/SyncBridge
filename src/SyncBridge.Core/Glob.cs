using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace SyncBridge.Core;

/// <summary>Simple wildcard matching: * (within a name), ** (across folders), ? (one character). Case-insensitive.</summary>
public static class Glob
{
    static readonly ConcurrentDictionary<string, Regex> Cache = new();

    public static bool IsMatch(string pattern, string text) => ToRegex(pattern).IsMatch(text);

    static Regex ToRegex(string pattern) => Cache.GetOrAdd(pattern, p =>
    {
        var sb = new StringBuilder("^");
        p = p.Replace('\\', '/').Trim('/');
        for (int i = 0; i < p.Length; i++)
        {
            char c = p[i];
            if (c == '*')
            {
                if (i + 1 < p.Length && p[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < p.Length && p[i + 1] == '/') { i++; sb.Append("(.*/)?"); }
                    else sb.Append(".*");
                }
                else sb.Append("[^/]*");
            }
            else if (c == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(c.ToString()));
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    });

    /// <summary>True if a pattern applies to this entry. Patterns without a slash match the name; patterns with one match the relative path.</summary>
    public static bool Matches(string pattern, string relPath, string name)
    {
        pattern = pattern.Trim();
        if (pattern.Length == 0) return false;
        bool hasSlash = pattern.Contains('/') || pattern.Contains('\\');
        return hasSlash ? IsMatch(pattern, relPath) : IsMatch(pattern, name);
    }
}
