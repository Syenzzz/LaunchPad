using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Launchpad.Services;

internal sealed record BrowserImportItem(string Url, string? Title, string? Favicon, string? Folder);

internal sealed class LocalBrowserBridge : IDisposable
{
    public const int Port = 47891;

    private readonly Func<string, bool> _existsCheck;
    private readonly Func<IReadOnlyList<string>, IReadOnlyList<string>> _checkUrls;
    private readonly Func<string, string?, string?, (bool Added, string Message)> _importUrl;
    private readonly Func<IReadOnlyList<BrowserImportItem>, bool, (int Added, int Skipped, string Message)> _importBatch;
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;

    public bool IsRunning { get; private set; }

    public LocalBrowserBridge(
        Func<string, bool> existsCheck,
        Func<IReadOnlyList<string>, IReadOnlyList<string>> checkUrls,
        Func<string, string?, string?, (bool Added, string Message)> importUrl,
        Func<IReadOnlyList<BrowserImportItem>, bool, (int Added, int Skipped, string Message)> importBatch)
    {
        _existsCheck = existsCheck;
        _checkUrls = checkUrls;
        _importUrl = importUrl;
        _importBatch = importBatch;
    }

    public void Start()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, Port);
            _listener.Start();
            IsRunning = true;
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }
        catch (SocketException)
        {
            IsRunning = false;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        IsRunning = false;
        try { _listener?.Stop(); } catch { }
        _cts.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener is not null)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client, token), token);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 5000;
            using var stream = client.GetStream();
            var request = await ReadHttpRequestAsync(stream, token).ConfigureAwait(false);
            if (request is null)
            {
                return;
            }

            var origin = request.Headers.TryGetValue("origin", out var o) ? o : "";
            var allowedOrigin = IsAllowedOrigin(origin) ? origin : "";

            if (string.Equals(request.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                await WriteResponseAsync(stream, 204, "", allowedOrigin, token).ConfigureAwait(false);
                return;
            }

            if (!string.IsNullOrEmpty(origin) && string.IsNullOrEmpty(allowedOrigin))
            {
                await WriteJsonAsync(stream, 403, new { ok = false, message = "Forbidden origin" }, "", token).ConfigureAwait(false);
                return;
            }

            if (string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase)
                && request.Path.StartsWith("/api/status", StringComparison.OrdinalIgnoreCase))
            {
                var queryUrl = ExtractQueryParam(request.Path, "url");
                var exists = !string.IsNullOrWhiteSpace(queryUrl) && _existsCheck(queryUrl);
                await WriteJsonAsync(stream, 200, new { ok = true, app = "LaunchPad", port = Port, exists }, allowedOrigin, token).ConfigureAwait(false);
                return;
            }

            if (string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase)
                && string.Equals(request.Path, "/api/check-urls", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var doc = JsonDocument.Parse(request.Body);
                    var urls = new List<string>();
                    if (doc.RootElement.TryGetProperty("urls", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in arr.EnumerateArray())
                        {
                            if (el.ValueKind == JsonValueKind.String && el.GetString() is { } u)
                            {
                                urls.Add(u);
                            }
                        }
                    }

                    var existing = _checkUrls(urls);
                    await WriteJsonAsync(stream, 200, new { ok = true, existing }, allowedOrigin, token).ConfigureAwait(false);
                }
                catch (JsonException)
                {
                    await WriteJsonAsync(stream, 400, new { ok = false, message = "请求格式无效" }, allowedOrigin, token).ConfigureAwait(false);
                }
                return;
            }

            if (string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase)
                && string.Equals(request.Path, "/api/import-url", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var doc = JsonDocument.Parse(request.Body);
                    var root = doc.RootElement;
                    var url = root.TryGetProperty("url", out var urlProp) ? urlProp.GetString() ?? "" : "";
                    var title = root.TryGetProperty("title", out var titleProp) ? titleProp.GetString() : null;
                    var favicon = root.TryGetProperty("favicon", out var favProp) ? favProp.GetString() : null;

                    if (!AppImportService.IsWebUrl(url))
                    {
                        await WriteJsonAsync(stream, 400, new { ok = false, message = "仅支持 http:// 或 https:// 网址" }, allowedOrigin, token).ConfigureAwait(false);
                        return;
                    }

                    var (added, message) = _importUrl(url, title, favicon);
                    await WriteJsonAsync(stream, 200, new { ok = true, added, message }, allowedOrigin, token).ConfigureAwait(false);
                }
                catch (JsonException)
                {
                    await WriteJsonAsync(stream, 400, new { ok = false, message = "请求格式无效" }, allowedOrigin, token).ConfigureAwait(false);
                }
                return;
            }

            if (string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase)
                && string.Equals(request.Path, "/api/import-batch", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var doc = JsonDocument.Parse(request.Body);
                    var root = doc.RootElement;
                    var groupByFolder = !root.TryGetProperty("groupByFolder", out var grpProp) || grpProp.GetBoolean();
                    var items = new List<BrowserImportItem>();

                    if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in arr.EnumerateArray())
                        {
                            if (el.ValueKind != JsonValueKind.Object) continue;
                            var url = el.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                            if (!AppImportService.IsWebUrl(url)) continue;
                            var title = el.TryGetProperty("title", out var t) ? t.GetString() : null;
                            var favicon = el.TryGetProperty("favicon", out var f) ? f.GetString() : null;
                            var folder = el.TryGetProperty("folder", out var fld) ? fld.GetString() : null;
                            items.Add(new BrowserImportItem(url, title, favicon, folder));
                        }
                    }

                    if (items.Count == 0)
                    {
                        await WriteJsonAsync(stream, 400, new { ok = false, message = "没有可导入的有效网址" }, allowedOrigin, token).ConfigureAwait(false);
                        return;
                    }

                    var (added, skipped, message) = _importBatch(items, groupByFolder);
                    await WriteJsonAsync(stream, 200, new { ok = true, added, skipped, message }, allowedOrigin, token).ConfigureAwait(false);
                }
                catch (JsonException)
                {
                    await WriteJsonAsync(stream, 400, new { ok = false, message = "请求格式无效" }, allowedOrigin, token).ConfigureAwait(false);
                }
                return;
            }

            await WriteJsonAsync(stream, 404, new { ok = false, message = "Not found" }, allowedOrigin, token).ConfigureAwait(false);
        }
    }

    private static bool IsAllowedOrigin(string origin) =>
        string.IsNullOrEmpty(origin)
        || origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase)
        || origin.StartsWith("extension://", StringComparison.OrdinalIgnoreCase);

    private static string? ExtractQueryParam(string path, string key)
    {
        var qIndex = path.IndexOf('?');
        if (qIndex < 0 || qIndex + 1 >= path.Length) return null;
        foreach (var pair in path[(qIndex + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            if (string.Equals(pair[..eq], key, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            }
        }
        return null;
    }

    private static async Task<HttpRequest?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        var headerEnd = -1;

        while (ms.Length < 1024 * 1024)
        {
            int read;
            try { read = await stream.ReadAsync(buffer, token).ConfigureAwait(false); }
            catch { return null; }
            if (read <= 0) break;
            ms.Write(buffer, 0, read);
            headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
            if (headerEnd >= 0) break;
        }

        if (headerEnd < 0) return null;

        var headerText = Encoding.UTF8.GetString(ms.GetBuffer(), 0, headerEnd);
        var lines = headerText.Split("\r\n");
        if (lines.Length == 0) return null;

        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0)
            {
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
            }
        }

        var contentLength = headers.TryGetValue("content-length", out var lenText) && int.TryParse(lenText, out var parsed)
            ? Math.Clamp(parsed, 0, 1024 * 1024)
            : 0;

        var bodyStart = headerEnd + 4;
        while (ms.Length - bodyStart < contentLength)
        {
            int read;
            try { read = await stream.ReadAsync(buffer, token).ConfigureAwait(false); }
            catch { break; }
            if (read <= 0) break;
            ms.Write(buffer, 0, read);
        }

        var bodyLen = Math.Min(contentLength, Math.Max(0, (int)ms.Length - bodyStart));
        var body = bodyLen > 0 ? Encoding.UTF8.GetString(ms.GetBuffer(), bodyStart, bodyLen) : "";
        return new HttpRequest(requestLine[0], requestLine[1], headers, body);
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (var i = 0; i <= length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return i;
            }
        }
        return -1;
    }

    private static Task WriteJsonAsync(NetworkStream stream, int status, object payload, string allowedOrigin, CancellationToken token) =>
        WriteResponseAsync(stream, status, JsonSerializer.Serialize(payload), allowedOrigin, token);

    private static async Task WriteResponseAsync(NetworkStream stream, int status, string body, string allowedOrigin, CancellationToken token)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var reason = status switch { 200 => "OK", 204 => "No Content", 400 => "Bad Request", 403 => "Forbidden", _ => "Not Found" };
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {status} {reason}\r\n");
        sb.Append("Content-Type: application/json; charset=utf-8\r\n");
        sb.Append($"Content-Length: {bodyBytes.Length}\r\n");
        sb.Append("Connection: close\r\n");
        if (!string.IsNullOrEmpty(allowedOrigin))
        {
            sb.Append($"Access-Control-Allow-Origin: {allowedOrigin}\r\n");
            sb.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
            sb.Append("Access-Control-Allow-Headers: Content-Type\r\n");
        }
        sb.Append("\r\n");

        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, token).ConfigureAwait(false);
        if (bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes, token).ConfigureAwait(false);
        }
    }

    private sealed record HttpRequest(string Method, string Path, Dictionary<string, string> Headers, string Body);
}
