using System.Collections.Concurrent;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Launchpad.Core;

namespace Launchpad.Services;

internal sealed partial class ShellIconCache(string dataDirectory)
{
    private const uint IconOnly = 0x00000004;
    private const uint BiggerIconOkay = 0x00000001;
    private static readonly Guid ImageFactoryId = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");
    private static readonly HttpClient FaviconClient = CreateHttpClient();
    private readonly string _cacheDirectory = Path.Combine(dataDirectory, "icons-144");
    private readonly ConcurrentDictionary<string, Lazy<Task<BitmapSource?>>> _loads = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, BitmapSource> _memoryCache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _workers = new(4);

    public BitmapSource? TryGetLoaded(string appId) =>
        _memoryCache.TryGetValue(appId, out var image) ? image : null;

    public Task<BitmapSource?> GetAsync(LaunchableApp app) =>
        _loads.GetOrAdd(app.Id, _ => new Lazy<Task<BitmapSource?>>(() => LoadAsync(app))).Value;

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3.5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }

    private async Task<BitmapSource?> LoadAsync(LaunchableApp app)
    {
        await _workers.WaitAsync().ConfigureAwait(false);
        try
        {
            var isWeb = AppImportService.IsWebUrl(app.ParsingName)
                && (app.IconSource is null || AppImportService.IsWebUrl(app.IconSource) || !File.Exists(app.IconSource));
            var cacheFileName = isWeb
                ? $"{app.Id.Replace(':', '_')}.hd2.png"
                : $"{app.Id.Replace(':', '_')}.png";
            var cachePath = Path.Combine(_cacheDirectory, cacheFileName);

            if (TryLoadCachedPng(cachePath) is { } cached)
            {
                _memoryCache[app.Id] = cached;
                return cached;
            }

            if (isWeb)
            {
                var fetched = await TryFetchBestWebIconAsync(app.ParsingName, app.IconSource).ConfigureAwait(false);
                var webIcon = await RunOnStaAsync(() =>
                    fetched is not null
                        ? ComposeHighQualityWebIcon(fetched)
                        : RenderWebBadge(app.Name, app.ParsingName)).ConfigureAwait(false);
                if (webIcon is not null)
                {
                    _memoryCache[app.Id] = webIcon;
                    SavePngAtomically(cachePath, webIcon);
                }
                return webIcon;
            }

            var shellIcon = await RunOnStaAsync(() => ExtractShellIcon(app, cachePath)).ConfigureAwait(false);
            if (shellIcon is not null)
            {
                _memoryCache[app.Id] = shellIcon;
            }
            return shellIcon;
        }
        finally
        {
            _workers.Release();
        }
    }

    private static Task<BitmapSource?> RunOnStaAsync(Func<BitmapSource?> work)
    {
        var completion = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(work()); }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true, Name = "Launchpad icon extraction" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private BitmapSource? ExtractShellIcon(LaunchableApp app, string path)
    {
        var interfaceId = ImageFactoryId;
        var iconSource = app.IconSource is { } shortcut && File.Exists(shortcut) ? shortcut : app.ParsingName;
        var factoryResult = NativeMethods.SHCreateItemFromParsingName(iconSource, IntPtr.Zero, ref interfaceId, out var factory);
        if (factoryResult < 0)
        {
            return null;
        }

        IntPtr bitmapHandle = IntPtr.Zero;
        try
        {
            var result = factory.GetImage(new NativeMethods.IconSize { Width = 144, Height = 144 }, IconOnly | BiggerIconOkay, out bitmapHandle);
            for (var attempt = 0; result == unchecked((int)0x8000000A) && attempt < 3; attempt++)
            {
                if (bitmapHandle != IntPtr.Zero) NativeMethods.DeleteObject(bitmapHandle);
                bitmapHandle = IntPtr.Zero;
                Thread.Sleep(100);
                result = factory.GetImage(new NativeMethods.IconSize { Width = 144, Height = 144 }, IconOnly | BiggerIconOkay, out bitmapHandle);
            }
            BitmapSource? image = result >= 0 && bitmapHandle != IntPtr.Zero
                ? Imaging.CreateBitmapSourceFromHBitmap(bitmapHandle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions())
                : ExtractFileIcon(app.ParsingName);
            if (image is null) return null;
            image.Freeze();
            SavePngAtomically(path, image);
            return image;
        }
        finally
        {
            if (bitmapHandle != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(bitmapHandle);
            }
            Marshal.ReleaseComObject(factory);
        }
    }

    private static async Task<BitmapSource?> TryFetchBestWebIconAsync(string url, string? explicitIconUrl)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var pageUri))
        {
            return null;
        }

        var origin = pageUri.GetLeftPart(UriPartial.Authority);
        var candidates = new List<Uri>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(Uri? uri)
        {
            if (uri is not null && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && seen.Add(uri.AbsoluteUri))
            {
                candidates.Add(uri);
            }
        }

        // 1. Discover high-res icon links from page <head> (apple-touch-icon, high-res PNG icons)
        foreach (var discovered in await DiscoverHtmlIconsAsync(pageUri).ConfigureAwait(false))
        {
            AddCandidate(discovered);
        }

        // 2. Standard Apple Touch Icon paths (usually 120-180px crisp PNG)
        AddCandidate(new Uri(origin + "/apple-touch-icon.png"));
        AddCandidate(new Uri(origin + "/apple-touch-icon-precomposed.png"));

        // 3. Explicit favicon from browser extension
        if (AppImportService.IsWebUrl(explicitIconUrl) && Uri.TryCreate(explicitIconUrl, UriKind.Absolute, out var explicitUri))
        {
            AddCandidate(explicitUri);
        }

        // 4. High-res favicon service fallbacks (skips gracefully if offline/unreachable)
        if (!pageUri.IsLoopback && pageUri.Host.Contains('.'))
        {
            AddCandidate(new Uri($"https://www.google.com/s2/favicons?sz=128&domain_url={Uri.EscapeDataString(origin)}"));
            AddCandidate(new Uri($"https://icons.duckduckgo.com/ip3/{Uri.EscapeDataString(pageUri.Host)}.ico"));
        }

        // 5. Traditional root favicon.ico
        AddCandidate(new Uri(origin + "/favicon.ico"));

        BitmapSource? best = null;
        var bestPixels = 0;

        foreach (var candidate in candidates)
        {
            var decoded = await TryDownloadAndDecodeImageAsync(candidate).ConfigureAwait(false);
            if (decoded is null) continue;

            var pixels = Math.Min(decoded.PixelWidth, decoded.PixelHeight);
            if (pixels > bestPixels)
            {
                best = decoded;
                bestPixels = pixels;
            }

            // Stop early as soon as we obtain a crisp >= 96px icon
            if (bestPixels >= 96)
            {
                break;
            }
        }

        return best;
    }

    private static async Task<List<Uri>> DiscoverHtmlIconsAsync(Uri pageUri)
    {
        var results = new List<(int Priority, Uri Uri)>();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, pageUri);
            req.Headers.Accept.ParseAdd("text/html,application/xhtml+xml");
            using var res = await FaviconClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return [];

            var contentType = res.Content.Headers.ContentType?.MediaType ?? "";
            if (!string.IsNullOrEmpty(contentType) && !contentType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                return [];
            }

            using var stream = await res.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var buffer = new byte[48 * 1024];
            var totalRead = 0;
            while (totalRead < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead)).ConfigureAwait(false);
                if (read <= 0) break;
                totalRead += read;
            }

            if (totalRead == 0) return [];
            var html = Encoding.UTF8.GetString(buffer, 0, totalRead);
            var headEnd = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            if (headEnd > 0) html = html[..headEnd];

            foreach (Match linkMatch in LinkTagRegex().Matches(html))
            {
                var tag = linkMatch.Value;
                var relMatch = RelAttrRegex().Match(tag);
                if (!relMatch.Success) continue;
                var rel = relMatch.Groups["val"].Value.ToLowerInvariant();
                if (!rel.Contains("icon", StringComparison.Ordinal)) continue;

                var hrefMatch = HrefAttrRegex().Match(tag);
                if (!hrefMatch.Success) continue;
                var href = System.Net.WebUtility.HtmlDecode(hrefMatch.Groups["val"].Value.Trim());
                if (string.IsNullOrWhiteSpace(href) || href.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                if (href.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) continue;

                if (!Uri.TryCreate(pageUri, href, out var iconUri)) continue;

                var priority = rel.Contains("apple-touch-icon", StringComparison.Ordinal) ? 200 : 100;
                var sizesMatch = SizesAttrRegex().Match(tag);
                if (sizesMatch.Success && int.TryParse(sizesMatch.Groups["w"].Value, out var w))
                {
                    priority += Math.Min(w, 512);
                }
                else if (href.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    priority += 64;
                }

                results.Add((priority, iconUri));
            }
        }
        catch
        {
        }

        return results
            .OrderByDescending(r => r.Priority)
            .Select(r => r.Uri)
            .Take(5)
            .ToList();
    }

    private static async Task<BitmapSource?> TryDownloadAndDecodeImageAsync(Uri uri)
    {
        try
        {
            using var response = await FaviconClient.GetAsync(uri).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;

            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (mediaType.Contains("svg", StringComparison.OrdinalIgnoreCase)
                || mediaType.Contains("html", StringComparison.OrdinalIgnoreCase)
                || mediaType.Contains("text/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length < 64 || bytes.Length > 1_500_000) return null;

            using var stream = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var bestFrame = decoder.Frames
                .OrderByDescending(f => f.PixelWidth * f.PixelHeight)
                .FirstOrDefault();
            if (bestFrame is null || bestFrame.PixelWidth < 16 || bestFrame.PixelHeight < 16) return null;

            bestFrame.Freeze();
            return bestFrame;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource ComposeHighQualityWebIcon(BitmapSource source)
    {
        const int size = 144;
        var minDim = Math.Min(source.PixelWidth, source.PixelHeight);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);

        using (var dc = visual.RenderOpen())
        {
            var cardRect = new Rect(10, 10, size - 20, size - 20);
            var cardClip = new RectangleGeometry(cardRect, 28, 28);

            if (minDim >= 64)
            {
                // High-resolution icon: crisp rounded crop at full tile size
                dc.PushClip(cardClip);
                var drawRect = FitInside(source.PixelWidth, source.PixelHeight, cardRect);
                dc.DrawImage(source, drawRect);
                dc.Pop();
            }
            else
            {
                // Low-resolution legacy favicon (16px-48px): place centered inside a clean rounded plate
                // instead of aggressively upscaling into blurry pixels
                var plateFill = new LinearGradientBrush(
                    Color.FromArgb(245, 250, 252, 255),
                    Color.FromArgb(235, 234, 239, 246),
                    90);
                var plateBorder = new Pen(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), 2);
                dc.DrawRoundedRectangle(plateFill, plateBorder, cardRect, 28, 28);

                var targetEdge = minDim <= 20 ? 64d : minDim <= 36 ? 78d : 92d;
                var innerBox = new Rect((size - targetEdge) / 2, (size - targetEdge) / 2, targetEdge, targetEdge);
                var drawRect = FitInside(source.PixelWidth, source.PixelHeight, innerBox);
                dc.DrawImage(source, drawRect);
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static Rect FitInside(int pixelWidth, int pixelHeight, Rect bounds)
    {
        var scale = Math.Min(bounds.Width / pixelWidth, bounds.Height / pixelHeight);
        var w = pixelWidth * scale;
        var h = pixelHeight * scale;
        return new Rect(bounds.X + (bounds.Width - w) / 2, bounds.Y + (bounds.Height - h) / 2, w, h);
    }

    private static BitmapSource RenderWebBadge(string name, string url)
    {
        const int size = 144;
        var label = ExtractBadgeLetter(name, url);
        var palette = new (Color Top, Color Bottom)[]
        {
            (Color.FromRgb(64, 152, 255), Color.FromRgb(38, 102, 224)),
            (Color.FromRgb(76, 184, 158), Color.FromRgb(42, 138, 118)),
            (Color.FromRgb(126, 118, 242), Color.FromRgb(82, 74, 204)),
            (Color.FromRgb(236, 136, 86), Color.FromRgb(198, 96, 54)),
            (Color.FromRgb(94, 168, 214), Color.FromRgb(54, 118, 168)),
        };
        var hash = Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(url));
        var (top, bottom) = palette[hash % palette.Length];

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var rect = new Rect(10, 10, size - 20, size - 20);
            var fill = new LinearGradientBrush(top, bottom, 45);
            var border = new Pen(new SolidColorBrush(Color.FromArgb(95, 255, 255, 255)), 2.5);
            dc.DrawRoundedRectangle(fill, border, rect, 28, 28);

            var formatted = new FormattedText(
                label,
                System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(FontService.ResolvePrimaryFont(), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                56,
                Brushes.White,
                1.0);
            dc.DrawText(formatted, new Point((size - formatted.Width) / 2, (size - formatted.Height) / 2 - 2));
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static string ExtractBadgeLetter(string name, string url)
    {
        var source = !string.IsNullOrWhiteSpace(name) ? name.Trim() : new Uri(url).Host;
        if (source.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && source.Length > 4)
        {
            source = source[4..];
        }

        foreach (var ch in source)
        {
            if (char.IsLetterOrDigit(ch))
            {
                return char.ToUpperInvariant(ch).ToString();
            }
        }

        return "W";
    }

    private BitmapSource? TryLoadCachedPng(string path)
    {
        if (!File.Exists(path)) return null;
        try { return LoadPng(path); }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FormatException) { return null; }
    }

    private void SavePngAtomically(string path, BitmapSource image)
    {
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using (var stream = File.Create(temporaryPath))
                {
                    encoder.Save(stream);
                }
                File.Move(temporaryPath, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static BitmapSource LoadPng(string path)
    {
        using var stream = File.OpenRead(path);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource? ExtractFileIcon(string path)
    {
        if (!File.Exists(path)) return null;
        using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
        if (icon is null) return null;
        return Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
    }

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTagRegex();

    [GeneratedRegex(@"\brel\s*=\s*(?:""(?<val>[^""]*)""|'(?<val>[^']*)'|(?<val>[^\s>]+))", RegexOptions.IgnoreCase)]
    private static partial Regex RelAttrRegex();

    [GeneratedRegex(@"\bhref\s*=\s*(?:""(?<val>[^""]*)""|'(?<val>[^']*)'|(?<val>[^\s>]+))", RegexOptions.IgnoreCase)]
    private static partial Regex HrefAttrRegex();

    [GeneratedRegex(@"\bsizes\s*=\s*[""']?(?<w>\d+)\s*x\s*\d+[""']?", RegexOptions.IgnoreCase)]
    private static partial Regex SizesAttrRegex();
}
