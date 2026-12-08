using System.Text.Json;

namespace Launchpad.Services;

internal sealed record BrowserBookmarkEntry(
    string Browser,
    string Profile,
    string FolderName,
    string Title,
    string Url);

internal static class BrowserBookmarksProvider
{
    public static Task<IReadOnlyList<BrowserBookmarkEntry>> LoadAsync() =>
        Task.Run<IReadOnlyList<BrowserBookmarkEntry>>(LoadInternal);

    private static IReadOnlyList<BrowserBookmarkEntry> LoadInternal()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roots = new (string Browser, string UserDataPath)[]
        {
            ("Edge", Path.Combine(localAppData, "Microsoft", "Edge", "User Data")),
            ("Chrome", Path.Combine(localAppData, "Google", "Chrome", "User Data")),
        };

        var results = new List<BrowserBookmarkEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (browser, userData) in roots)
        {
            if (!Directory.Exists(userData)) continue;
            foreach (var profileDir in EnumerateProfileDirectories(userData))
            {
                var bookmarkFile = Path.Combine(profileDir, "Bookmarks");
                if (!File.Exists(bookmarkFile)) continue;
                var profileName = Path.GetFileName(profileDir);
                ReadBookmarkFile(bookmarkFile, browser, profileName, results, seen);
            }
        }

        return results;
    }

    private static IEnumerable<string> EnumerateProfileDirectories(string userData)
    {
        var defaultDir = Path.Combine(userData, "Default");
        if (Directory.Exists(defaultDir))
        {
            yield return defaultDir;
        }

        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(userData, "Profile *"); }
        catch { yield break; }

        foreach (var dir in dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            yield return dir;
        }
    }

    private static void ReadBookmarkFile(
        string filePath,
        string browser,
        string profile,
        List<BrowserBookmarkEntry> results,
        HashSet<string> seen)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("roots", out var roots)) return;

            foreach (var rootProp in roots.EnumerateObject())
            {
                if (rootProp.Value.ValueKind != JsonValueKind.Object) continue;
                var defaultFolder = rootProp.Name switch
                {
                    "bookmark_bar" => "收藏夹栏",
                    "other" => "其他收藏夹",
                    "synced" => "移动设备收藏夹",
                    _ => rootProp.Name,
                };
                WalkNode(rootProp.Value, browser, profile, defaultFolder, isRootContainer: true, results, seen);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
    }

    private static void WalkNode(
        JsonElement node,
        string browser,
        string profile,
        string currentFolder,
        bool isRootContainer,
        List<BrowserBookmarkEntry> results,
        HashSet<string> seen)
    {
        var type = node.TryGetProperty("type", out var typeProp) ? typeProp.GetString() : null;
        var name = node.TryGetProperty("name", out var nameProp) ? (nameProp.GetString() ?? "").Trim() : "";

        if (string.Equals(type, "url", StringComparison.OrdinalIgnoreCase))
        {
            var url = node.TryGetProperty("url", out var urlProp) ? (urlProp.GetString() ?? "").Trim() : "";
            if (!AppImportService.IsWebUrl(url)) return;
            var dedupeKey = $"{browser}|{currentFolder}|{url}";
            if (!seen.Add(dedupeKey)) return;

            var title = string.IsNullOrWhiteSpace(name) ? url : name;
            results.Add(new BrowserBookmarkEntry(browser, profile, currentFolder, title, url));
            return;
        }

        if (!node.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var folder = isRootContainer ? currentFolder : (string.IsNullOrWhiteSpace(name) ? currentFolder : name);
        foreach (var child in children.EnumerateArray())
        {
            if (child.ValueKind == JsonValueKind.Object)
            {
                WalkNode(child, browser, profile, folder, isRootContainer: false, results, seen);
            }
        }
    }
}
