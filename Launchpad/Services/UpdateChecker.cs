using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Launchpad.Core;

namespace Launchpad.Services;

internal sealed record ReleaseUpdateInfo(
    string VersionTag,
    string Title,
    string ReleaseNotes,
    string DownloadUrl,
    string ReleasePageUrl);

internal static class UpdateChecker
{
    private const string LatestReleaseApi = "https://api.github.com/repos/Syenzzz/LaunchPad/releases/latest";
    private const string ReleasesPageUrl = "https://github.com/Syenzzz/LaunchPad/releases/latest";
    private static readonly HttpClient Client = CreateClient();

    public static string CurrentVersion { get; } = ReadCurrentVersion();

    public static async Task<(ReleaseUpdateInfo? Update, string? Error)> CheckLatestAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await Client.GetAsync(LatestReleaseApi, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, $"检查更新失败（HTTP {(int)response.StatusCode}）");
            }

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString()?.Trim() ?? "" : "";
            if (!VersionCompare.IsNewer(tagName, CurrentVersion))
            {
                return (null, null);
            }

            var title = root.TryGetProperty("name", out var nameProp) && !string.IsNullOrWhiteSpace(nameProp.GetString())
                ? nameProp.GetString()!.Trim()
                : $"LaunchPad {tagName}";
            var body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString()?.Trim() ?? "" : "";
            var htmlUrl = root.TryGetProperty("html_url", out var urlProp) && AppImportService.IsWebUrl(urlProp.GetString())
                ? urlProp.GetString()!.Trim()
                : ReleasesPageUrl;

            var downloadUrl = htmlUrl;
            if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    var assetName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    var assetUrl = asset.TryGetProperty("browser_download_url", out var au) ? au.GetString() ?? "" : "";
                    if (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && AppImportService.IsWebUrl(assetUrl))
                    {
                        downloadUrl = assetUrl;
                        break;
                    }
                }
            }

            return (new ReleaseUpdateInfo(tagName, title, body, downloadUrl, htmlUrl), null);
        }
        catch (OperationCanceledException)
        {
            return (null, "检查更新超时");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            return (null, "无法连接到 GitHub 检查更新");
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"LaunchPad/{CurrentVersion}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static string ReadCurrentVersion()
    {
        var info = typeof(UpdateChecker).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plusIndex = info.IndexOf('+');
            return plusIndex > 0 ? info[..plusIndex] : info;
        }

        return typeof(UpdateChecker).Assembly.GetName().Version?.ToString(3) ?? "2.0.0";
    }
}
