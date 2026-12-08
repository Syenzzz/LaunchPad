using System.Windows;
using System.Windows.Media;

namespace Launchpad.Services;

internal static class FontService
{
    private const string FallbackFontStack = ".PingFang SC, PingFang SC, Microsoft YaHei UI, Segoe UI";
    private static FontFamily? _cached;

    public static FontFamily ResolvePrimaryFont()
    {
        if (_cached is not null)
        {
            return _cached;
        }

        foreach (var dir in GetCandidateFontDirectories())
        {
            var resolved = TryLoadFromDirectory(dir);
            if (resolved is not null)
            {
                _cached = resolved;
                return _cached;
            }
        }

        _cached = new FontFamily(FallbackFontStack);
        return _cached;
    }

    public static void Apply(Window window)
    {
        var font = ResolvePrimaryFont();
        window.FontFamily = font;
        window.Resources["PrimaryFont"] = font;
        if (Application.Current is not null)
        {
            Application.Current.Resources["PrimaryFont"] = font;
        }
    }

    private static IEnumerable<string> GetCandidateFontDirectories()
    {
        var assemblyDir = Path.GetDirectoryName(typeof(FontService).Assembly.Location);
        if (!string.IsNullOrEmpty(assemblyDir))
        {
            yield return Path.Combine(assemblyDir, "Resources", "Fonts");
        }

        if (!string.IsNullOrEmpty(AppContext.BaseDirectory))
        {
            var baseFonts = Path.Combine(AppContext.BaseDirectory, "Resources", "Fonts");
            if (!string.Equals(baseFonts, assemblyDir is null ? null : Path.Combine(assemblyDir, "Resources", "Fonts"), StringComparison.OrdinalIgnoreCase))
            {
                yield return baseFonts;
            }
        }

        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Windows", "Fonts");
    }

    private static FontFamily? TryLoadFromDirectory(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return null;
            }

            var pingFangFamily = Fonts.GetFontFamilies(directory)
                .FirstOrDefault(f => f.FamilyNames.Values.Any(name =>
                    name.Contains("PingFang SC", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("苹方-简", StringComparison.OrdinalIgnoreCase)));

            if (pingFangFamily is null)
            {
                return null;
            }

            var uriPrefix = new Uri(directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).AbsoluteUri;
            var primaryName = pingFangFamily.FamilyNames.Values
                .FirstOrDefault(n => n.Contains("PingFang SC", StringComparison.OrdinalIgnoreCase))
                ?? ".PingFang SC";
            return new FontFamily($"{uriPrefix}#{primaryName}, {FallbackFontStack}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UriFormatException or ArgumentException)
        {
            return null;
        }
    }
}
