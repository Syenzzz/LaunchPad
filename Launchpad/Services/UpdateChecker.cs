using System.Net;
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
    private const string RepoSlug = "Syenzzz/LaunchPad";
    private const string LatestReleaseApi = $"https://api.github.com/repos/{RepoSlug}/releases/latest";
    private const string ReleasesPageUrl = $"https://github.com/{RepoSlug}/releases/latest";
    public static string CurrentVersion { get; } = ReadCurrentVersion();
    private static readonly HttpClient ApiClient = CreateApiClient();
    private static readonly HttpClient RedirectClient = CreateRedirectClient();

    public static async Task<(ReleaseUpdateInfo? Update, string? Error)> CheckLatestAsync(CancellationToken cancellationToken = default)
    {
        var apiResult = await CheckViaApiAsync(cancellationToken).ConfigureAwait(false);
        if (apiResult.Succeeded)
        {
            return (apiResult.Update, null);
        }

        // Fallback to web redirect check when GitHub API is rate-limited (403/429) or unreachable
        var redirectResult = await CheckViaWebRedirectAsync(cancellationToken).ConfigureAwait(false);
        if (redirectResult.Succeeded)
        {
            return (redirectResult.Update, null);
        }

        return (null, redirectResult.Error ?? apiResult.Error ?? "无法连接到 GitHub 检查更新");
    }

    private static async Task<(bool Succeeded, ReleaseUpdateInfo? Update, string? Error)> CheckViaApiAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await ApiClient.GetAsync(LatestReleaseApi, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (false, null, $"检查更新失败（HTTP {(int)response.StatusCode}）");
            }

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString()?.Trim() ?? "" : "";
            if (!VersionCompare.IsNewer(tagName, CurrentVersion))
            {
                return (true, null, null);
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

            return (true, new ReleaseUpdateInfo(tagName, title, body, downloadUrl, htmlUrl), null);
        }
        catch (OperationCanceledException)
        {
            return (false, null, "检查更新超时");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        {
            return (false, null, "无法连接到 GitHub 检查更新");
        }
    }

    private static async Task<(bool Succeeded, ReleaseUpdateInfo? Update, string? Error)> CheckViaWebRedirectAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, ReleasesPageUrl);
            using var response = await RedirectClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var location = response.Headers.Location?.ToString();
            if ((response.StatusCode is HttpStatusCode.Found or HttpStatusCode.MovedPermanently or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                && VersionCompare.TryExtractTagFromReleaseUrl(location, out var tag))
            {
                if (!VersionCompare.IsNewer(tag, CurrentVersion))
                {
                    return (true, null, null);
                }

                var pageUrl = $"https://github.com/{RepoSlug}/releases/tag/{Uri.EscapeDataString(tag)}";
                var downloadUrl = $"https://github.com/{RepoSlug}/releases/download/{Uri.EscapeDataString(tag)}/Launchpad-win-x64.zip";
                return (true, new ReleaseUpdateInfo(tag, $"LaunchPad {tag}", "", downloadUrl, pageUrl), null);
            }

            return (false, null, $"检查更新失败（HTTP {(int)response.StatusCode}）");
        }
        catch (OperationCanceledException)
        {
            return (false, null, "检查更新超时");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return (false, null, "无法连接到 GitHub 检查更新");
        }
    }

    private static HttpClient CreateApiClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.UserAgent.TryParseAdd($"LaunchPad/{CurrentVersion}");
        client.DefaultRequestHeaders.Accept.TryParseAdd("application/vnd.github+json");
        return client;
    }

    private static HttpClient CreateRedirectClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        client.DefaultRequestHeaders.UserAgent.TryParseAdd($"LaunchPad/{CurrentVersion}");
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
