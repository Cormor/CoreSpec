using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CoreSpec.Control;

public sealed partial class ReleaseUpdateService
{
    private sealed record ReleaseInfo(string Version, string Notes, JsonElement? Assets);
    private sealed record ReleaseAsset(string Version, string Name, string? ApiUrl, long? Size);
    private DateTimeOffset _apiRetryAfter;

    private HttpMessageHandler CreateHttpHandler()
    {
        if (_handlerFactory != null)
            return _handlerFactory();

        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseProxy = true,
            Proxy = HttpClient.DefaultProxy,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.Zero
        };
    }

    private async Task<ReleaseInfo> DiscoverLatestAsync(HttpClient client, CancellationToken ct)
    {
        string api = $"https://api.github.com/repos/{_repo}/releases/latest";
        using var response = await TryOpenApiAsync(client, api, json: true, ct).ConfigureAwait(false);
        if (response == null)
            return await DiscoverOfficialTagAsync(client, ct).ConfigureAwait(false);

        byte[] bytes = await ReadBytesAsync(response, ApiResponseLimit, ct).ConfigureAwait(false);
        string apiText;
        try
        {
            apiText = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException("GitHub Release 响应不是有效的 UTF-8 编码");
        }

        using JsonDocument releaseDoc = JsonDocument.Parse(apiText);
        JsonElement data = releaseDoc.RootElement;
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("draft", out JsonElement draftEl) || draftEl.ValueKind != JsonValueKind.False ||
            !data.TryGetProperty("prerelease", out JsonElement preEl) || preEl.ValueKind != JsonValueKind.False ||
            !data.TryGetProperty("tag_name", out JsonElement tagEl) || tagEl.ValueKind != JsonValueKind.String ||
            !data.TryGetProperty("assets", out JsonElement assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("GitHub Release 格式无效");
        }

        string tagName = tagEl.GetString() ?? "";
        if (!tagName.StartsWith("v", StringComparison.Ordinal))
            throw new InvalidDataException("GitHub Release 标签格式无效");

        string targetVersion = tagName[1..];
        ParseVersion(targetVersion);

        string githubNotes = data.TryGetProperty("body", out JsonElement bodyEl) && bodyEl.ValueKind == JsonValueKind.String
            ? TruncateUtf16(bodyEl.GetString() ?? "", 20000)
            : "";
        return new ReleaseInfo(targetVersion, githubNotes, assetsEl.Clone());
    }

    // "latest" is a discovery endpoint, not a download authority. Take only the
    // version from the unmodified Location header. Never follow the supplied URI.
    private async Task<ReleaseInfo> DiscoverOfficialTagAsync(HttpClient client, CancellationToken ct)
    {
        string releases = $"https://github.com/{_repo}/releases";
        var latest = new Uri($"{releases}/latest/download/{ManifestAssetName}");
        using var response = await SendAsync(client, latest, json: false, ct).ConfigureAwait(false);
        string prefix = $"{releases}/download/v";
        string suffix = "/" + ManifestAssetName;
        string? raw = SingleHeader(response, "Location");
        if (response.StatusCode != HttpStatusCode.Found || raw == null ||
            raw.Length <= prefix.Length + suffix.Length ||
            !raw.StartsWith(prefix, StringComparison.Ordinal) || !raw.EndsWith(suffix, StringComparison.Ordinal))
            throw new InvalidDataException("GitHub API 限流，无法确认官方发布标签");

        string version = raw[prefix.Length..^suffix.Length];
        ParseVersion(version);
        return new ReleaseInfo(version, "", null);
    }

    private async Task<HttpResponseMessage> OpenAssetAsync(HttpClient client, ReleaseAsset asset, CancellationToken ct)
    {
        if (asset.ApiUrl != null)
        {
            var response = await TryOpenApiAsync(client, asset.ApiUrl, json: false, ct).ConfigureAwait(false);
            if (response != null) return response;
        }

        // Built solely from the configured repository, strict version and validated asset name.
        var pinned = new Uri($"https://github.com/{_repo}/releases/download/v{asset.Version}/{asset.Name}");
        var first = await SendAsync(client, pinned, json: false, ct).ConfigureAwait(false);
        return await FollowAssetRedirectsAsync(client, first, ct).ConfigureAwait(false);
    }

    // A null result has exactly one meaning: the API itself reported a quota
    // limit, or we are still respecting its retry time. Other failures propagate.
    private async Task<HttpResponseMessage?> TryOpenApiAsync(HttpClient client, string url, bool json, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_stateLock)
        {
            if (_apiRetryAfter > _utcNowProvider()) return null;
        }
        var uri = ValidateRequestUri(url, initial: true, _repo);
        var response = await SendAsync(client, uri, json, ct).ConfigureAwait(false);
        if (RecordApiLimit(response))
        {
            response.Dispose();
            return null;
        }
        return await FollowAssetRedirectsAsync(client, response, ct).ConfigureAwait(false);
    }

    private static string? SingleHeader(HttpResponseMessage response, string name) =>
        response.Headers.NonValidated.TryGetValues(name, out var values) && values.Count == 1
            ? values.First() : null;

    private bool RecordApiLimit(HttpResponseMessage response)
    {
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
            return false;
        bool exhausted = SingleHeader(response, "X-RateLimit-Remaining") == "0";
        RetryConditionHeaderValue.TryParse(SingleHeader(response, "Retry-After"), out var retry);
        if (response.StatusCode == HttpStatusCode.Forbidden && !exhausted && retry == null) return false;

        DateTimeOffset now = _utcNowProvider();
        DateTimeOffset until = retry?.Date ?? now;
        if (retry?.Delta is TimeSpan delay && delay > TimeSpan.Zero && delay < DateTimeOffset.MaxValue - now)
            until = now + delay;
        if (exhausted && long.TryParse(SingleHeader(response, "X-RateLimit-Reset"), NumberStyles.None,
                CultureInfo.InvariantCulture, out long reset) && reset <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            var resetTime = DateTimeOffset.FromUnixTimeSeconds(reset);
            if (resetTime > until) until = resetTime;
        }
        if (until <= now) until = now.AddMinutes(1);
        lock (_stateLock)
        {
            if (until > _apiRetryAfter) _apiRetryAfter = until;
        }
        return true;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Uri uri, bool json, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd($"{DefaultAppId}-updater");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(
            json ? "application/vnd.github+json" : "application/octet-stream"));
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            // Transport exceptions may contain proxy addresses or transient CDN credentials.
            throw new HttpRequestException("无法连接 GitHub 发布通道，请检查网络或代理设置。", null, ex.StatusCode);
        }
    }

    private async Task<HttpResponseMessage> FollowAssetRedirectsAsync(
        HttpClient client, HttpResponseMessage response, CancellationToken ct)
    {
        for (int hop = 0; ; hop++)
        {
            if (response.StatusCode == HttpStatusCode.OK) return response;
            Uri next;
            using (response)
            {
                int code = (int)response.StatusCode;
                if (code is not (301 or 302 or 303 or 307 or 308))
                    throw new HttpRequestException($"无法获取更新（HTTP {code}）", null, response.StatusCode);
                string? location = SingleHeader(response, "Location");
                if (hop >= MaxRedirects || location == null)
                    throw new InvalidOperationException("更新下载重定向无效");
                next = ValidateRequestUri(location, initial: false, _repo);
                if (!IsAssetCdn(next))
                    throw new InvalidOperationException("更新下载重定向不属于 GitHub 发布资产");
            }
            response = await SendAsync(client, next, json: false, ct).ConfigureAwait(false);
        }
    }

    private static bool IsAssetCdn(Uri uri) =>
        string.Equals(uri.Host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(uri.Host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    private ReleaseAsset ResolveAsset(ReleaseInfo release, string name, long limit)
    {
        if (!IsValidAssetName(name)) throw new InvalidDataException("更新资产名称无效");
        if (release.Assets is not JsonElement assets)
            return new ReleaseAsset(release.Version, name, null, null);

        var source = FindUniqueReleaseAsset(assets, _repo, "v" + release.Version, name);
        if (source.Size > limit) throw new InvalidDataException("更新资产大小超出允许范围");
        return new ReleaseAsset(release.Version, name, source.ApiUrl, source.Size);
    }

    private async Task<byte[]> FetchAssetBytesAsync(
        HttpClient client, ReleaseAsset asset, long limit, CancellationToken ct)
    {
        using var response = await OpenAssetAsync(client, asset, ct).ConfigureAwait(false);
        byte[] bytes = await ReadBytesAsync(response, asset.Size ?? limit, ct).ConfigureAwait(false);
        if (asset.Size.HasValue && bytes.LongLength != asset.Size.Value)
            throw new InvalidDataException("下载内容与发布资产大小不符");
        return bytes;
    }

    private static async Task<byte[]> ReadBytesAsync(
        HttpResponseMessage response, long limit, CancellationToken ct)
    {
        long? length = response.Content.Headers.ContentLength;
        ValidateContentLength(length, limit);
        using Stream src = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = length.HasValue ? new MemoryStream((int)length.Value) : new MemoryStream();
        byte[] chunk = new byte[Math.Min(16384L, limit)];
        int read;
        while ((read = await src.ReadAsync(chunk.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit)
                throw new InvalidDataException("更新资产大小超出允许范围");
            buffer.Write(chunk, 0, read);
        }
        if (length.HasValue && buffer.Length != length.Value)
            throw new InvalidDataException("更新下载不完整");
        return buffer.ToArray();
    }

    private async Task<(long Size, string Sha256)> FetchFileWithRedirectsAsync(
        HttpClient client,
        ReleaseAsset asset,
        long maxBytes,
        Func<FileStream> createDestination,
        Action<long, long?>? onProgress,
        CancellationToken ct)
    {
        using HttpResponseMessage response = await OpenAssetAsync(client, asset, ct).ConfigureAwait(false);
        long? contentLength = response.Content.Headers.ContentLength;
        ValidateContentLength(contentLength, maxBytes);

        using Stream src = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        // The staging service owns this exclusive handle through validation.
        var fs = createDestination();
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        byte[] buffer = new byte[65536];
        long total = 0;
        long lastReportMs = 0;
        int read;
        while ((read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException("更新资产大小超出允许范围");
            hasher.AppendData(buffer, 0, read);
            await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

            if (onProgress != null)
            {
                long nowMs = Environment.TickCount64;
                if (nowMs - lastReportMs >= 100 || total == (contentLength ?? maxBytes))
                {
                    lastReportMs = nowMs;
                    onProgress(total, contentLength ?? maxBytes);
                }
            }
        }

        if (contentLength is long expectedLen && total != expectedLen)
            throw new InvalidDataException("更新下载不完整");

        await fs.FlushAsync(ct).ConfigureAwait(false);
        fs.Flush(flushToDisk: true);
        return (total, Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant());
    }

    private static (string ApiUrl, long Size) FindUniqueReleaseAsset(
        JsonElement assetsEl,
        string repo,
        string tagName,
        string assetName)
    {
        JsonElement? matched = null;
        int count = 0;
        foreach (JsonElement item in assetsEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object &&
                item.TryGetProperty("name", out JsonElement nameEl) &&
                nameEl.ValueKind == JsonValueKind.String &&
                string.Equals(nameEl.GetString(), assetName, StringComparison.Ordinal))
            {
                count++;
                matched = item;
            }
        }

        if (count != 1 || matched == null)
            throw new InvalidDataException($"Release 需要一个匹配资产：{assetName}");

        JsonElement candidate = matched.Value;
        string expectedDownloadUrl = $"https://github.com/{repo}/releases/download/{tagName}/{Uri.EscapeDataString(assetName)}";
        if (!candidate.TryGetProperty("browser_download_url", out JsonElement dlEl) ||
            dlEl.ValueKind != JsonValueKind.String ||
            !string.Equals(dlEl.GetString(), expectedDownloadUrl, StringComparison.Ordinal) ||
            !TryGetStrictInt64(candidate, "id", out long id) || id < 1)
        {
            throw new InvalidDataException("更新资产不属于此 Release");
        }

        if (!TryGetStrictInt64(candidate, "size", out long size) || size < 1)
            throw new InvalidDataException("Release 资产大小无效");

        return ($"https://api.github.com/repos/{repo}/releases/assets/{id}", size);
    }

    private static void ValidateContentLength(long? contentLength, long maxBytes)
    {
        if (contentLength is long len && (len < 0 || len > maxBytes))
            throw new InvalidDataException("更新资产大小超出允许范围");
    }
}
