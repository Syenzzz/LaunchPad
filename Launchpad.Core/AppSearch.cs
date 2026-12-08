using System.Text;

namespace Launchpad.Core;

public static class AppSearch
{
    public static IReadOnlyList<LaunchableApp> Filter(IEnumerable<LaunchableApp> apps, string query)
    {
        var search = query.Trim();
        if (string.IsNullOrEmpty(search))
        {
            return apps.ToArray();
        }

        return apps
            .Select((app, index) => (App: app, Index: index, Score: Score(app.Name, search)))
            .Where(entry => entry.Score > 0)
            .OrderByDescending(entry => entry.Score)
            .ThenBy(entry => entry.Index)
            .Select(entry => entry.App)
            .ToArray();
    }

    public static bool Matches(string text, string query)
    {
        var search = query.Trim();
        return string.IsNullOrEmpty(search) || Score(text, search) > 0;
    }

    public static int Score(string name, string query)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return 0;
        }

        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return 100;
        }

        if (name.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return 85;
        }

        var normalizedQuery = NormalizeAsciiQuery(query);
        if (string.IsNullOrEmpty(normalizedQuery))
        {
            return 0;
        }

        var (fullPinyin, initials, wordInitials) = BuildSearchKeys(name);
        if (initials.StartsWith(normalizedQuery, StringComparison.Ordinal))
        {
            return 78;
        }

        if (wordInitials.StartsWith(normalizedQuery, StringComparison.Ordinal))
        {
            return 74;
        }

        if (fullPinyin.StartsWith(normalizedQuery, StringComparison.Ordinal))
        {
            return 70;
        }

        if (initials.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            return 64;
        }

        if (wordInitials.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            return 60;
        }

        if (fullPinyin.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            return 55;
        }

        return 0;
    }

    private static string NormalizeAsciiQuery(string query)
    {
        var sb = new StringBuilder(query.Length);
        foreach (var ch in query)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
            else if (PinyinData.TryGetPinyin(ch, out var py))
            {
                sb.Append(py);
            }
        }
        return sb.ToString();
    }

    private static (string FullPinyin, string Initials, string WordInitials) BuildSearchKeys(string text)
    {
        var full = new StringBuilder(text.Length * 3);
        var initials = new StringBuilder(text.Length);
        var wordInitials = new StringBuilder(text.Length);
        var inAsciiWord = false;
        char prev = '\0';

        foreach (var ch in text)
        {
            if (PinyinData.TryGetPinyin(ch, out var py))
            {
                full.Append(py);
                initials.Append(py[0]);
                wordInitials.Append(py[0]);
                inAsciiWord = false;
            }
            else if (char.IsAsciiLetterOrDigit(ch))
            {
                var lower = char.ToLowerInvariant(ch);
                full.Append(lower);
                var isCamelBoundary = inAsciiWord && char.IsAsciiLetterUpper(ch) && char.IsAsciiLetterLower(prev);
                if (!inAsciiWord || isCamelBoundary)
                {
                    initials.Append(lower);
                    wordInitials.Append(lower);
                }
                inAsciiWord = true;
            }
            else
            {
                inAsciiWord = false;
            }
            prev = ch;
        }

        return (full.ToString(), initials.ToString(), wordInitials.ToString());
    }
}
