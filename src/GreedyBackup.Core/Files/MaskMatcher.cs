using System.Text;
using System.Text.RegularExpressions;

namespace GreedyBackup.Core.Files;

/// <summary>
/// Glob masks for include/exclude filters.
/// A mask without a backslash is matched against the file/folder name; a mask with a backslash
/// is matched against the path relative to the source root. Supports *, ?, **.
/// </summary>
public static class MaskMatcher
{
    public static bool IsIncluded(string relativePath, string fileName, IReadOnlyList<string> patterns)
        => patterns.Count == 0 || patterns.Any(p => Matches(p, relativePath, fileName));

    public static bool IsExcluded(string relativePath, string fileName, IReadOnlyList<string> patterns)
        => patterns.Count > 0 && patterns.Any(p => Matches(p, relativePath, fileName));

    public static bool Matches(string pattern, string relativePath, string fileName)
    {
        var p = pattern.Replace('/', '\\').Trim();
        if (p.Length == 0)
        {
            return false;
        }

        var target = p.Contains('\\') ? relativePath.Replace('/', '\\') : fileName;
        var regex = "^" + ConvertGlob(p) + "$";
        return Regex.IsMatch(target, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string ConvertGlob(string pattern)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    if (i + 2 < pattern.Length && pattern[i + 2] == '\\')
                    {
                        sb.Append(@"(?:.*\\)?");
                        i += 2;
                    }
                    else
                    {
                        sb.Append(".*");
                        i += 1;
                    }
                }
                else
                {
                    sb.Append(@"[^\\]*");
                }
            }
            else if (c == '?')
            {
                sb.Append(@"[^\\]");
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }
        return sb.ToString();
    }
}
