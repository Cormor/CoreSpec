using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoreSpec.Native;

namespace CoreSpec.Control;

public sealed record ReleaseNoteEntry(string Version, string Notes);

public sealed record ManifestArtifact(
    string Kind,
    string Name,
    long Size,
    string Sha256,
    string? HotfixKind = null,
    string? BaseVersion = null,
    string? ModuleVersion = null);

public sealed record UpdateManifest(
    int Schema,
    string AppId,
    string Repo,
    string Platform,
    string Arch,
    string Channel,
    string Version,
    IReadOnlyList<ManifestArtifact> Artifacts,
    IReadOnlyList<ReleaseNoteEntry> ReleaseNotes);

public sealed record UpdateCheckResult(
    string CurrentVersion,
    string? LatestVersion,
    bool Available,
    bool Verified,
    bool CanDownload,
    bool CanApply,
    string ReleaseUrl,
    string Notes,
    string GithubNotes,
    IReadOnlyList<ReleaseNoteEntry> History,
    IReadOnlyList<ReleaseNoteEntry> VersionHistory,
    string NotesStatus,
    string? NotesError,
    string? TrustError,
    string? AssetName,
    long AssetSize,
    string? AssetSha256,
    string CertificateFingerprint,
    string? StagedPath);

public sealed record UpdateDownloadResult(
    string Version,
    string AssetName,
    long Size,
    string Sha256,
    string StagedPath);

public sealed record ApplyUpdatePlan(
    string TargetVersion,
    string StagedExePath,
    string TargetExePath,
    string ExpectedSha256)
{
    public string TargetSha256 { get; init; } = "";
}

/// <summary>
/// On-demand, zero-resident signed release update verifier and downloader (schema 2).
/// Never creates background timers or long-lived HttpClient instances while idle in tray.
/// </summary>
public sealed partial class ReleaseUpdateService
{
    public const string DefaultAppId = "corespec";
    public const string DefaultRepo = "Cormor/CoreSpec";
    public const string DefaultPlatform = "win32";
    public const string DefaultArch = "x64";
    public const string DefaultChannel = "stable";
    public const string ManifestAssetName = "lixing-update-manifest.json";
    public const string SignatureAssetName = "lixing-update-manifest.sig";
    public const string EmbeddedCertificateResourceName = "CoreSpec.Control.release-certificate.cer";
    public const string EmbeddedCertificateSha256 = "18433d307b60c6962508c20e35e36206851bf69e2683a24fa43b2ec689ae69ca";

    public const long ApiResponseLimit = 2L * 1024 * 1024;
    public const long ManifestLimit = 256L * 1024;
    public const long SignatureLimit = 4096L;
    public const long PortableLimit = 128L * 1024 * 1024;
    public const int MaxRedirects = 4;

    private static readonly Regex VersionRegex = new(@"^(?:0|[1-9][0-9]{0,5})(?:\.(?:0|[1-9][0-9]{0,5})){2}\z", RegexOptions.Compiled);
    private static readonly Regex AppIdRegex = new(@"^[A-Za-z][A-Za-z0-9-]{0,63}\z", RegexOptions.Compiled);
    private static readonly Regex RepoRegex = new(@"^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z", RegexOptions.Compiled);
    private static readonly Regex ShortTokenRegex = new(@"^[a-z0-9-]{1,24}\z", RegexOptions.Compiled);
    private static readonly Regex ChannelRegex = new(@"^[a-z][a-z0-9-]{0,23}\z", RegexOptions.Compiled);
    private static readonly Regex KindRegex = new(@"^[a-z][a-z0-9-]{0,39}\z", RegexOptions.Compiled);
    private static readonly Regex HotfixKindRegex = new(@"^[a-z][a-z0-9-]{0,31}\z", RegexOptions.Compiled);
    private static readonly Regex Sha256HexRegex = new(@"^[a-f0-9]{64}\z", RegexOptions.Compiled);
    private static readonly Regex AssetIdRegex = new(@"^[1-9][0-9]*\z", RegexOptions.Compiled);
    private static readonly Regex ValidAssetNameRegex = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,159}\z", RegexOptions.Compiled);
    private static readonly Regex WindowsReservedNameRegex = new(@"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex TrustFileRegex = new(@"^(?:0|[1-9][0-9]{0,5})(?:\.(?:0|[1-9][0-9]{0,5})){2}\.sha256\z", RegexOptions.Compiled);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _currentVersion;
    private readonly string _repo;
    private readonly byte[] _certificateBytes;
    private readonly string _expectedCertSha256;
    private readonly string _trustDir;
    private readonly string _stageRootDir;
    private readonly Func<HttpMessageHandler>? _handlerFactory;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    private readonly object _stateLock = new();
    private long _requestSequence;
    private VerifiedReleaseState? _verified;
    private StagedReleaseState? _staged;
    // A hint only: no signature, transport URL, download or install authority.
    private PackageHint? _lastPackage;

    private sealed record PackageHint(byte[] ManifestBytes, ManifestArtifact PortableSpec, string Path);

    private sealed record VerifiedReleaseState(
        string TargetVersion,
        byte[] ManifestBytes,
        byte[] SignatureBytes,
        ManifestArtifact PortableSpec,
        ReleaseAsset Source);

    private sealed record StagedReleaseState(
        VerifiedReleaseState Verified,
        string StagedExePath);

    public ReleaseUpdateService(
        string currentVersion,
        byte[]? certificateBytes = null,
        string? expectedCertSha256 = null,
        string? trustDir = null,
        string? stageRootDir = null,
        Func<HttpMessageHandler>? handlerFactory = null,
        Func<DateTimeOffset>? utcNowProvider = null,
        string repo = DefaultRepo)
    {
        ParseVersion(currentVersion);
        if (!RepoRegex.IsMatch(repo) || repo.Split('/')[1] is "." or "..")
            throw new ArgumentException("发布仓库格式无效", nameof(repo));

        _currentVersion = currentVersion;
        _repo = repo;
        _certificateBytes = certificateBytes ?? LoadEmbeddedCertificateBytes();
        _expectedCertSha256 = (expectedCertSha256 ?? EmbeddedCertificateSha256).ToLowerInvariant();
        _trustDir = string.IsNullOrWhiteSpace(trustDir) ? CoreSpecPaths.UpdateTrustDir : Path.GetFullPath(trustDir);
        _stageRootDir = string.IsNullOrWhiteSpace(stageRootDir) ? CoreSpecPaths.UpdatesStageDir : Path.GetFullPath(stageRootDir);
        _handlerFactory = handlerFactory;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public string CurrentVersion => _currentVersion;
    public string CertificateFingerprint => _expectedCertSha256;

    public static byte[] LoadEmbeddedCertificateBytes()
    {
        using Stream? stream = typeof(ReleaseUpdateService).Assembly.GetManifestResourceStream(EmbeddedCertificateResourceName);
        if (stream == null)
            throw new InvalidOperationException($"内置发布证书资源缺失：{EmbeddedCertificateResourceName}");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public static (int Major, int Minor, int Patch) ParseVersion(string? value)
    {
        if (string.IsNullOrEmpty(value) || !VersionRegex.IsMatch(value))
            throw new InvalidDataException("版本号必须为三段无前导零数字");
        string[] parts = value.Split('.');
        return (
            int.Parse(parts[0], CultureInfo.InvariantCulture),
            int.Parse(parts[1], CultureInfo.InvariantCulture),
            int.Parse(parts[2], CultureInfo.InvariantCulture));
    }

    public static int CompareVersion(string left, string right)
    {
        var a = ParseVersion(left);
        var b = ParseVersion(right);
        int c = a.Major.CompareTo(b.Major);
        if (c != 0) return c;
        c = a.Minor.CompareTo(b.Minor);
        return c != 0 ? c : a.Patch.CompareTo(b.Patch);
    }

    public static bool IsValidAssetName(string? name)
    {
        return !string.IsNullOrEmpty(name)
            && ValidAssetNameRegex.IsMatch(name)
            && !name.EndsWith('.')
            && !WindowsReservedNameRegex.IsMatch(name);
    }

    public static string Sha256Hex(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static X509Certificate2 LoadAndValidateCertificate(
        byte[] certBytes,
        string? expectedSha256 = null,
        DateTimeOffset? nowUtc = null)
    {
        if (certBytes == null || certBytes.Length == 0)
            throw new InvalidDataException("发布证书数据为空");

        string targetHash = (expectedSha256 ?? EmbeddedCertificateSha256).ToLowerInvariant();
        if (!Sha256HexRegex.IsMatch(targetHash))
            throw new InvalidDataException("证书指纹格式无效");

        X509Certificate2 cert = X509CertificateLoader.LoadCertificate(certBytes);
        try
        {
            if (!string.Equals(Sha256Hex(cert.RawData), targetHash, StringComparison.Ordinal))
                throw new CryptographicException("发布证书与应用内置指纹不匹配");

            if (!cert.SubjectName.RawData.SequenceEqual(cert.IssuerName.RawData))
                throw new CryptographicException("发布证书信任锚无效（非自签证书）");

            using RSA? rsa = cert.GetRSAPublicKey();
            if (rsa == null || rsa.KeySize < 3072)
                throw new CryptographicException("发布证书信任锚无效（公钥非 RSA-3072+）");

            DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
            DateTimeOffset notBefore = new(cert.NotBefore.ToUniversalTime(), TimeSpan.Zero);
            DateTimeOffset notAfter = new(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero);
            if (now < notBefore || now > notAfter)
                throw new CryptographicException("发布证书已超出有效期");

            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(cert);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationTime = now.UtcDateTime;
            if (!chain.Build(cert))
                throw new CryptographicException("发布证书自签链验证失败");

            return cert;
        }
        catch
        {
            cert.Dispose();
            throw;
        }
    }

    public static UpdateManifest VerifyManifest(
        byte[] manifestBytes,
        byte[] signatureBytes,
        byte[] certificateBytes,
        string expectedVersion,
        string? expectedCertSha256 = null,
        DateTimeOffset? nowUtc = null,
        string expectedRepo = DefaultRepo)
    {
        ParseVersion(expectedVersion);
        if (manifestBytes == null || manifestBytes.Length == 0 || manifestBytes.Length > ManifestLimit)
            throw new InvalidDataException("更新清单大小超出允许范围");
        if (signatureBytes == null || signatureBytes.Length == 0 || signatureBytes.Length > SignatureLimit)
            throw new InvalidDataException("更新签名大小无效");

        using X509Certificate2 cert = LoadAndValidateCertificate(certificateBytes, expectedCertSha256, nowUtc);
        using RSA? rsa = cert.GetRSAPublicKey();
        if (rsa == null || !rsa.VerifyData(manifestBytes, signatureBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new CryptographicException("更新清单签名校验失败");

        string jsonText;
        try
        {
            jsonText = StrictUtf8.GetString(manifestBytes);
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException("更新清单不是有效的 UTF-8 编码");
        }

        UpdateManifest manifest = ParseAndValidateManifestJson(jsonText);
        if (manifest.AppId != DefaultAppId ||
            manifest.Repo != expectedRepo ||
            manifest.Platform != DefaultPlatform ||
            manifest.Arch != DefaultArch ||
            manifest.Channel != DefaultChannel ||
            manifest.Version != expectedVersion)
        {
            throw new InvalidDataException("签名清单与本应用或发布版本不匹配");
        }

        string expectedPortableName = $"CoreSpec-v{expectedVersion}-win-x64.exe";
        var portable = manifest.Artifacts.FirstOrDefault(a => a.Kind == "portable");
        if (portable == null ||
            !string.Equals(portable.Name, expectedPortableName, StringComparison.Ordinal) ||
            portable.Size < 1 ||
            portable.Size > PortableLimit)
        {
            throw new InvalidDataException("签名清单缺少兼容的 win-x64 单文件资产");
        }

        return manifest;
    }

    public static UpdateManifest ParseAndValidateManifestJson(string jsonText)
    {
        using JsonDocument doc = JsonDocument.Parse(jsonText);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("更新清单格式无效");

        if (!TryGetStrictInt(root, "schema", out int schema) || schema != 2)
            throw new InvalidDataException("更新清单标识无效");

        string appId = GetRequiredString(root, "appId");
        string repo = GetRequiredString(root, "repo");
        string platform = GetRequiredString(root, "platform");
        string arch = GetRequiredString(root, "arch");
        string channel = GetRequiredString(root, "channel");
        string ver = GetRequiredString(root, "version");

        if (!AppIdRegex.IsMatch(appId) ||
            !RepoRegex.IsMatch(repo) ||
            !ShortTokenRegex.IsMatch(platform) ||
            !ShortTokenRegex.IsMatch(arch) ||
            !ChannelRegex.IsMatch(channel))
        {
            throw new InvalidDataException("更新清单标识无效");
        }

        ParseVersion(ver);

        if (!root.TryGetProperty("artifacts", out JsonElement artifactsEl) ||
            artifactsEl.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("更新清单缺少有效资产");
        }

        int artCount = artifactsEl.GetArrayLength();
        if (artCount < 1 || artCount > 30)
            throw new InvalidDataException("更新清单缺少有效资产");

        var artifacts = new List<ManifestArtifact>(artCount);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenKinds = new HashSet<string>(StringComparer.Ordinal);

        foreach (JsonElement item in artifactsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("更新清单资产绑定无效");

            string kind = GetRequiredString(item, "kind");
            string name = GetRequiredString(item, "name");
            string sha256 = GetRequiredString(item, "sha256");
            if (!TryGetStrictInt64(item, "size", out long size) || size < 1)
                throw new InvalidDataException("更新清单资产绑定无效");

            if (!KindRegex.IsMatch(kind) ||
                !IsValidAssetName(name) ||
                !Sha256HexRegex.IsMatch(sha256) ||
                !seenNames.Add(name) ||
                !seenKinds.Add(kind))
            {
                throw new InvalidDataException("更新清单资产绑定无效");
            }

            string? hotfixKind = null;
            string? baseVersion = null;
            string? moduleVersion = null;
            if (kind == "hotfix")
            {
                hotfixKind = GetRequiredString(item, "hotfixKind");
                if (!HotfixKindRegex.IsMatch(hotfixKind))
                    throw new InvalidDataException("热更新类型无效");
                if (item.TryGetProperty("baseVersion", out JsonElement bvEl) && bvEl.ValueKind != JsonValueKind.Undefined)
                {
                    if (bvEl.ValueKind != JsonValueKind.String) throw new InvalidDataException("热更新基础版本无效");
                    baseVersion = bvEl.GetString();
                    ParseVersion(baseVersion);
                }
                if (item.TryGetProperty("moduleVersion", out JsonElement mvEl) && mvEl.ValueKind != JsonValueKind.Undefined)
                {
                    if (mvEl.ValueKind != JsonValueKind.String) throw new InvalidDataException("热更新组件版本无效");
                    moduleVersion = mvEl.GetString();
                    ParseVersion(moduleVersion);
                }
            }

            artifacts.Add(new ManifestArtifact(kind, name, size, sha256, hotfixKind, baseVersion, moduleVersion));
        }

        if (!root.TryGetProperty("releaseNotes", out JsonElement notesEl) ||
            notesEl.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("此版本未提供跨版本更新日志");
        }

        var notes = ValidateReleaseNotesArray(notesEl, ver);
        return new UpdateManifest(schema, appId, repo, platform, arch, channel, ver, artifacts, notes);
    }

    private static List<ReleaseNoteEntry> ValidateReleaseNotesArray(JsonElement notesEl, string targetVersion)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<ReleaseNoteEntry>();
        bool hasTarget = false;

        foreach (JsonElement item in notesEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("更新日志格式无效");

            string ver = GetRequiredString(item, "version");
            string notes = GetRequiredString(item, "notes");
            var parsed = ParseVersion(ver);
            string key = $"{parsed.Major}.{parsed.Minor}.{parsed.Patch}";
            if (!seen.Add(key) ||
                CompareVersion(ver, targetVersion) > 0 ||
                string.IsNullOrWhiteSpace(notes) ||
                Encoding.UTF8.GetByteCount(notes) > 20000)
            {
                throw new InvalidDataException("更新日志内容无效");
            }

            if (CompareVersion(ver, targetVersion) == 0)
                hasTarget = true;

            entries.Add(new ReleaseNoteEntry(ver, notes));
        }

        if (!hasTarget)
            throw new InvalidDataException("更新日志缺少目标版本说明");

        entries.Sort((a, b) => CompareVersion(a.Version, b.Version));
        return entries;
    }

    public static Uri ValidateRequestUri(string rawUrl, bool initial, string repo = DefaultRepo)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) || ContainsControlChar(rawUrl))
            throw new InvalidOperationException("下载地址不属于配置的 GitHub Release");

        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? uri))
            throw new InvalidOperationException("下载地址不属于配置的 GitHub Release");

        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort ||
            uri.Port != 443 ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException("下载地址不属于配置的 GitHub Release");
        }

        string latestApi = $"https://api.github.com/repos/{repo}/releases/latest";
        string assetApiPrefix = $"https://api.github.com/repos/{repo}/releases/assets/";

        if (string.Equals(uri.AbsoluteUri, latestApi, StringComparison.Ordinal))
            return uri;

        if (uri.AbsoluteUri.StartsWith(assetApiPrefix, StringComparison.Ordinal))
        {
            string suffix = uri.AbsoluteUri[assetApiPrefix.Length..];
            if (AssetIdRegex.IsMatch(suffix))
                return uri;
        }

        if (!initial && IsAssetCdn(uri))
        {
            return uri;
        }

        throw new InvalidOperationException("下载地址不属于配置的 GitHub Release");
    }

    public static bool TryValidateReleaseUrl(string? rawUrl, out string normalizedUrl, string repo = DefaultRepo)
    {
        normalizedUrl = "";
        if (string.IsNullOrWhiteSpace(rawUrl) || ContainsControlChar(rawUrl))
            return false;

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? uri))
            return false;

        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort ||
            uri.Port != 443 ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        string expectedPrefix = $"/{repo}/releases";
        string path = uri.AbsolutePath;
        bool pathAllowed =
            string.Equals(path, expectedPrefix, StringComparison.Ordinal) ||
            path.StartsWith(expectedPrefix + "/", StringComparison.Ordinal);

        if (!pathAllowed || rawUrl.Contains("..", StringComparison.Ordinal))
            return false;

        normalizedUrl = uri.AbsoluteUri;
        return true;
    }

    public static void RecordTrust(string trustDir, string targetVersion, byte[] manifestBytes) =>
        CheckTrust(trustDir, targetVersion, manifestBytes, record: true);

    private static void CheckTrust(string trustDir, string targetVersion, byte[] manifestBytes, bool record)
    {
        ParseVersion(targetVersion);
        string fullTrustDir = Path.GetFullPath(trustDir);
        SelfUpdateApplier.EnsureNoReparsePointInChain(fullTrustDir);
        if (!record && !Directory.Exists(fullTrustDir)) return;
        if (record) Directory.CreateDirectory(fullTrustDir);
        SelfUpdateApplier.EnsureNoReparsePointInChain(fullTrustDir);

        foreach (string path in Directory.EnumerateFiles(fullTrustDir, "*.sha256", SearchOption.TopDirectoryOnly))
        {
            string fileName = Path.GetFileName(path);
            if (!TrustFileRegex.IsMatch(fileName))
                continue;
            string seenVer = fileName[..^".sha256".Length];
            if (CompareVersion(seenVer, targetVersion) > 0)
                throw new InvalidOperationException("此签名版本早于已验证的发布版本");
        }

        string dest = Path.Combine(fullTrustDir, $"{targetVersion}.sha256");
        SelfUpdateApplier.EnsureNoReparsePointInChain(dest);
        string signatureId = Sha256Hex(manifestBytes);

        if (File.Exists(dest))
        {
            string existing = File.ReadAllText(dest, StrictUtf8).Trim();
            if (!string.Equals(existing, signatureId, StringComparison.Ordinal))
                throw new InvalidOperationException("此版本与此前验证的清单不同，拒绝替换已发布版本");
            return;
        }

        if (!record) return;
        string tmp = Path.Combine(fullTrustDir, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] payload = StrictUtf8.GetBytes(signatureId);
                fs.Write(payload, 0, payload.Length);
                fs.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(tmp, dest, overwrite: false);
            }
            catch (IOException) when (File.Exists(dest))
            {
                SelfUpdateApplier.EnsureNoReparsePointInChain(dest);
                string existing = File.ReadAllText(dest, StrictUtf8).Trim();
                if (!string.Equals(existing, signatureId, StringComparison.Ordinal))
                    throw new InvalidOperationException("此版本与此前验证的清单不同，拒绝替换已发布版本");
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            catch
            {
            }
        }
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        long seq;
        lock (_stateLock)
        {
            _verified = null;
            _staged = null;
            seq = ++_requestSequence;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        ct = deadline.Token;
        using var client = new HttpClient(CreateHttpHandler());
        var release = await DiscoverLatestAsync(client, ct).ConfigureAwait(false);
        string targetVersion = release.Version;
        string githubNotes = release.Notes;
        int comparison = CompareVersion(targetVersion, _currentVersion);
        bool available = comparison > 0;
        string fallbackReleaseUrl = $"https://github.com/{_repo}/releases";
        string releaseUrl = $"{fallbackReleaseUrl}/tag/v{targetVersion}";

        try
        {
            var manifestAsset = ResolveAsset(release, ManifestAssetName, ManifestLimit);
            var sigAsset = ResolveAsset(release, SignatureAssetName, SignatureLimit);
            var manifestFetchTask = FetchAssetBytesAsync(client, manifestAsset, ManifestLimit, ct);
            var sigFetchTask = FetchAssetBytesAsync(client, sigAsset, SignatureLimit, ct);
            await Task.WhenAll(manifestFetchTask, sigFetchTask).ConfigureAwait(false);

            byte[] manifestBytes = await manifestFetchTask.ConfigureAwait(false);
            byte[] sigBytes = await sigFetchTask.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            UpdateManifest manifest = VerifyManifest(
                manifestBytes,
                sigBytes,
                _certificateBytes,
                targetVersion,
                _expectedCertSha256,
                _utcNowProvider(),
                _repo);

            ManifestArtifact? portableSpec = null;
            ReleaseAsset? portableSource = null;
            string expectedPortableName = $"CoreSpec-v{targetVersion}-win-x64.exe";

            foreach (ManifestArtifact entry in manifest.Artifacts)
            {
                var location = ResolveAsset(release, entry.Name, long.MaxValue);
                if (location.Size.HasValue && entry.Size != location.Size.Value)
                    throw new InvalidDataException($"资产大小与签名清单不一致：{entry.Name}");

                if (entry.Kind == "portable")
                {
                    if (!string.Equals(entry.Name, expectedPortableName, StringComparison.Ordinal) ||
                        entry.Size < 1 || entry.Size > PortableLimit)
                    {
                        throw new InvalidDataException("单文件更新资产不符合本应用约定");
                    }
                    portableSpec = entry;
                    portableSource = location;
                }
            }

            if (portableSpec == null || portableSource == null)
                throw new InvalidDataException("签名清单缺少兼容的 win-x64 单文件资产");

            PackageHint? hint;
            // A signed older public release may be displayed but must never create
            // a rollback anchor or an actionable download. Check existing anchors either way.
            lock (_stateLock)
            {
                ct.ThrowIfCancellationRequested();
                if (seq != _requestSequence)
                    throw new InvalidOperationException("发现较新的检查请求，请使用最新结果");
                CheckTrust(_trustDir, targetVersion, manifestBytes, record: comparison >= 0);
                hint = available ? _lastPackage : null;
            }

            // Even a synchronous transport must not hash an EXE on the caller's STA.
            using var lease = hint != null && hint.PortableSpec == portableSpec &&
                hint.ManifestBytes.AsSpan().SequenceEqual(manifestBytes)
                ? await Task.Run(() => TryOpenPackage(hint), ct).ConfigureAwait(false)
                : null;
            var history = manifest.ReleaseNotes
                .Where(n => CompareVersion(n.Version, _currentVersion) > 0)
                .ToList();
            var versionHistory = manifest.ReleaseNotes.Reverse().ToList();
            string targetNotes = manifest.ReleaseNotes.First(n => CompareVersion(n.Version, targetVersion) == 0).Notes;

            lock (_stateLock)
            {
                ct.ThrowIfCancellationRequested();
                if (seq != _requestSequence)
                    throw new InvalidOperationException("发现较新的检查请求，请使用最新结果");
                if (available)
                {
                    _verified = new VerifiedReleaseState(targetVersion, manifestBytes, sigBytes, portableSpec, portableSource);
                    if (lease != null) _staged = new StagedReleaseState(_verified, lease.Name);
                }
            }

            return new UpdateCheckResult(
                CurrentVersion: _currentVersion,
                LatestVersion: targetVersion,
                Available: available,
                Verified: true,
                CanDownload: available && lease == null,
                CanApply: lease != null,
                ReleaseUrl: releaseUrl,
                Notes: targetNotes,
                GithubNotes: githubNotes,
                History: history,
                VersionHistory: versionHistory,
                NotesStatus: "complete",
                NotesError: null,
                TrustError: null,
                AssetName: portableSpec.Name,
                AssetSize: portableSpec.Size,
                AssetSha256: portableSpec.Sha256,
                CertificateFingerprint: _expectedCertSha256,
                StagedPath: null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new UpdateCheckResult(
                CurrentVersion: _currentVersion,
                LatestVersion: targetVersion,
                Available: available,
                Verified: false,
                CanDownload: false,
                CanApply: false,
                ReleaseUrl: TryValidateReleaseUrl(releaseUrl, out string validUrl, _repo) ? validUrl : fallbackReleaseUrl,
                Notes: "",
                GithubNotes: githubNotes,
                History: Array.Empty<ReleaseNoteEntry>(),
                VersionHistory: Array.Empty<ReleaseNoteEntry>(),
                NotesStatus: "unavailable",
                NotesError: ex.Message,
                TrustError: ex.Message,
                AssetName: null,
                AssetSize: 0,
                AssetSha256: null,
                CertificateFingerprint: _expectedCertSha256,
                StagedPath: null);
        }
    }

    private FileStream? TryOpenPackage(PackageHint hint)
    {
        try
        {
            return SelfUpdateApplier.IsStrictlyInsideDirectory(hint.Path, _stageRootDir)
                ? OpenVerifiedImage(hint.Path, hint.PortableSpec.Sha256, hint.PortableSpec.Size)
                : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Local file loss must not discard a successful online check.
            return null;
        }
    }

    public async Task<UpdateDownloadResult> DownloadUpdateAsync(
        Action<long, long?>? onProgress = null,
        CancellationToken ct = default)
    {
        VerifiedReleaseState? verified;
        lock (_stateLock)
        {
            if (_staged != null) throw new InvalidOperationException("更新包已就绪，无需重复下载");
            verified = _verified;
        }

        if (verified == null || CompareVersion(verified.TargetVersion, _currentVersion) <= 0)
            throw new InvalidOperationException("当前没有可下载的已验证新版本，请先检查更新");

        SelfUpdateApplier.EnsureNoReparsePointInChain(_stageRootDir);
        Directory.CreateDirectory(_stageRootDir);
        SelfUpdateApplier.EnsureNoReparsePointInChain(_stageRootDir);

        string pkgDir = Path.Combine(_stageRootDir, $"package-{verified.TargetVersion}-{Guid.NewGuid():N}");
        if (Directory.Exists(pkgDir)) throw new IOException("无法创建独立更新目录");
        Directory.CreateDirectory(pkgDir);
        string destPath = Path.Combine(pkgDir, verified.PortableSpec.Name);
        FileStream? ownedFile = null;
        bool committed = false;
        FileStream CreatePackageFile()
        {
            SelfUpdateApplier.EnsureNoReparsePointInChain(destPath);
            return ownedFile = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        }

        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(180));
            ct = deadline.Token;
            using var client = new HttpClient(CreateHttpHandler())
            {
                Timeout = TimeSpan.FromSeconds(180)
            };

            var result = await FetchFileWithRedirectsAsync(
                client,
                verified.Source,
                verified.PortableSpec.Size,
                CreatePackageFile,
                onProgress,
                ct).ConfigureAwait(false);

            if (result.Size != verified.PortableSpec.Size ||
                !string.Equals(result.Sha256, verified.PortableSpec.Sha256, StringComparison.Ordinal))
            {
                throw new InvalidDataException("更新资产与签名清单不一致");
            }

            lock (_stateLock)
            {
                ct.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_verified, verified) || _staged != null)
                    throw new InvalidOperationException("检查状态已变化，请重新检查更新");
                _staged = new StagedReleaseState(verified, destPath);
                _lastPackage = new PackageHint(verified.ManifestBytes, verified.PortableSpec, destPath);
                committed = true;
            }

            return new UpdateDownloadResult(
                verified.TargetVersion,
                verified.PortableSpec.Name,
                result.Size,
                result.Sha256,
                destPath);
        }
        finally
        {
            if (committed) ownedFile?.Dispose();
            else TryRemovePartialPackage(pkgDir, ownedFile);
        }
    }

    /// <summary>
    /// Re-verifies in-memory manifest+signature, trust ledger, single-handle staged file hash,
    /// and probes write permission on the target executable directory before launching updater.
    /// </summary>
    public ApplyUpdatePlan PrepareApplyUpdate(string? targetExePath)
    {
        if (!SelfUpdateApplier.IsLocalDestination(targetExePath))
            throw new InvalidOperationException("自动安装仅支持本地磁盘，请将核鉴复制到本地后再更新");
        return PrepareApplyUpdate(targetExePath, SelfUpdateApplier.ReadVersion);
    }

    internal ApplyUpdatePlan PrepareApplyUpdate(string? targetExePath, Func<string, string?> readVersion)
    {
        StagedReleaseState? staged;
        lock (_stateLock)
        {
            staged = _staged;
            if (staged == null || !ReferenceEquals(staged.Verified, _verified))
                throw new InvalidOperationException("更新包已失效，请重新检查并下载更新");
        }

        var v = staged.Verified;
        VerifyManifest(
            v.ManifestBytes,
            v.SignatureBytes,
            _certificateBytes,
            v.TargetVersion,
            _expectedCertSha256,
            _utcNowProvider(),
            _repo);
        RecordTrust(_trustDir, v.TargetVersion, v.ManifestBytes);

        string stagedFull = Path.GetFullPath(staged.StagedExePath);
        if (!SelfUpdateApplier.IsStrictlyInsideDirectory(stagedFull, _stageRootDir))
            throw new InvalidOperationException("更新暂存路径越界，已拒绝应用");
        SelfUpdateApplier.EnsureNoReparsePointInChain(stagedFull);

        using var candidate = OpenVerifiedImage(stagedFull, v.PortableSpec.Sha256, v.PortableSpec.Size);
        if (readVersion(stagedFull) != v.TargetVersion)
            throw new InvalidDataException("更新包的程序标识或版本与清单不符，请重新下载");

        if (!SelfUpdateApplier.IsLocalDriveAbsolutePath(targetExePath))
            throw new InvalidOperationException("无法定位当前本地程序路径（已拒绝 UNC 或设备路径）");

        string targetFull = Path.GetFullPath(targetExePath!);
        if (!targetFull.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(targetFull))
            throw new InvalidOperationException("目标可执行文件无效或不存在");
        if (string.Equals(targetFull, stagedFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("目标路径与暂存更新包相同，已拒绝应用");

        SelfUpdateApplier.EnsureNoReparsePointInChain(targetFull);
        using var target = File.Open(targetFull, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (readVersion(targetFull) != _currentVersion || CompareVersion(v.TargetVersion, _currentVersion) <= 0)
            throw new InvalidOperationException("本机程序已变化或不是更早版本，请重启核鉴后检查更新");
        string targetSha256 = ComputeStreamSha256(target);
        ProbeDirectoryWritable(Path.GetDirectoryName(targetFull)!, stagedFull);

        lock (_stateLock)
        {
            if (!ReferenceEquals(_staged, staged) || !ReferenceEquals(_verified, v))
                throw new InvalidOperationException("更新包已变化，请重新检查更新");
        }
        return new ApplyUpdatePlan(v.TargetVersion, stagedFull, targetFull, v.PortableSpec.Sha256)
        {
            TargetSha256 = targetSha256
        };
    }

    // Keep this read lease through Process.Start, not just through the last digest check.
    public static FileStream OpenVerifiedUpdater(ApplyUpdatePlan plan) =>
        OpenVerifiedImage(plan.StagedExePath, plan.ExpectedSha256);

    internal static FileStream OpenVerifiedImage(string path, string expectedSha256, long? expectedSize = null)
    {
        SelfUpdateApplier.EnsureNoReparsePointInChain(path);
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (expectedSize.HasValue && stream.Length != expectedSize.Value)
                throw new InvalidDataException("更新资产大小已变化，请重新下载");
            if (!string.Equals(ComputeStreamSha256(stream), expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("程序文件校验失败，请重新检查更新");
            stream.Position = 0;
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal static void ProbeDirectoryWritable(string targetDir, string stagedPath)
    {
        SelfUpdateApplier.EnsureNoReparsePointInChain(targetDir);
        try
        {
            using var probe = SelfUpdateApplier.OpenDestinationLease(targetDir);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 80 or 183)
        {
            throw new InvalidOperationException("程序目录正在被占用，请稍后再试", ex);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new UnauthorizedAccessException(
                $"无法写入程序目录（{targetDir}）。请检查目录权限和磁盘空间，或手动用已验证的暂存包替换：{stagedPath}",
                ex);
        }
    }

    internal static string ComputeStreamSha256(Stream stream)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            hasher.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    private static bool TryGetStrictInt(JsonElement obj, string prop, out int value)
    {
        value = 0;
        return obj.TryGetProperty(prop, out JsonElement el) &&
               el.ValueKind == JsonValueKind.Number &&
               el.TryGetInt32(out value);
    }

    private static bool TryGetStrictInt64(JsonElement obj, string prop, out long value)
    {
        value = 0;
        return obj.TryGetProperty(prop, out JsonElement el) &&
               el.ValueKind == JsonValueKind.Number &&
               el.TryGetInt64(out value);
    }

    private static string GetRequiredString(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out JsonElement el) || el.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"更新清单缺少字段：{prop}");
        return el.GetString() ?? "";
    }

    private static bool ContainsControlChar(string s)
    {
        foreach (char ch in s)
        {
            if (char.IsControl(ch)) return true;
        }
        return false;
    }

    private static string TruncateUtf16(string s, int maxLen) =>
        s.Length <= maxLen ? s : s[..maxLen];

    private static void TryRemovePartialPackage(string dir, FileStream? ownedFile)
    {
        try
        {
            // Never remove an existing file if CreateNew failed. Hold the
            // exclusive lease to the last moment; leave a changed path alone.
            if (ownedFile != null)
            {
                string path = ownedFile.Name;
                long length;
                DateTime created;
                using (ownedFile)
                {
                    length = ownedFile.Length;
                    created = File.GetCreationTimeUtc(path);
                }
                SelfUpdateApplier.EnsureNoReparsePointInChain(path);
                var current = new FileInfo(path);
                if (current.Exists && current.Length == length && current.CreationTimeUtc == created)
                    current.Delete();
            }
            SelfUpdateApplier.EnsureNoReparsePointInChain(dir);
            Directory.Delete(dir, recursive: false);
        }
        catch
        {
        }
    }
}

/// <summary>
/// Fail-closed silent self-update applier invoked before ApplicationConfiguration.Initialize()
/// and SingleInstanceManager via --apply-update / --cleanup-update-stage.
/// </summary>
public static partial class SelfUpdateApplier
{
    private static readonly Regex Sha256HexRegex = new(@"^[a-f0-9]{64}\z", RegexOptions.Compiled);

    public sealed record ApplyUpdateArgs(
        bool IsApplyUpdate,
        string? TargetExePath,
        uint ParentPid,
        long ParentCreateTime,
        string? ExpectedSha256,
        bool Relaunch)
    {
        public string? TargetSha256 { get; init; }
    }

    public static bool HasApplyUpdateFlag(string[]? args) =>
        args != null && args.Any(a => string.Equals(a, "--apply-update", StringComparison.OrdinalIgnoreCase));

    public static string? ExtractCleanupStageArg(string[]? args)
    {
        if (args == null) return null;
        foreach (string a in args)
        {
            if (a.StartsWith("--cleanup-update-stage=", StringComparison.OrdinalIgnoreCase))
            {
                string val = a["--cleanup-update-stage=".Length..].Trim();
                return string.IsNullOrWhiteSpace(val) ? null : val;
            }
        }
        return null;
    }

    public static ApplyUpdateArgs ParseApplyArgs(string[]? args)
    {
        bool isApply = false;
        string? target = null;
        uint parentPid = 0;
        long parentCt = 0;
        string? expectedSha256 = null;
        string? targetSha256 = null;
        bool relaunch = false;

        if (args != null)
        {
            foreach (string raw in args)
            {
                string a = raw ?? "";
                if (a.Equals("--apply-update", StringComparison.OrdinalIgnoreCase))
                    isApply = true;
                else if (a.StartsWith("--target=", StringComparison.OrdinalIgnoreCase))
                    target = a["--target=".Length..].Trim();
                else if (a.StartsWith("--parent-pid=", StringComparison.OrdinalIgnoreCase))
                {
                    if (!uint.TryParse(a["--parent-pid=".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out parentPid))
                        return new ApplyUpdateArgs(false, null, 0, 0, null, false);
                }
                else if (a.StartsWith("--parent-ct=", StringComparison.OrdinalIgnoreCase))
                {
                    if (!long.TryParse(a["--parent-ct=".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out parentCt))
                        return new ApplyUpdateArgs(false, null, 0, 0, null, false);
                }
                else if (a.StartsWith("--expected-sha256=", StringComparison.OrdinalIgnoreCase))
                    expectedSha256 = a["--expected-sha256=".Length..].Trim().ToLowerInvariant();
                else if (a.StartsWith("--target-sha256=", StringComparison.OrdinalIgnoreCase))
                    targetSha256 = a["--target-sha256=".Length..].Trim().ToLowerInvariant();
                else if (a.Equals("--relaunch", StringComparison.OrdinalIgnoreCase))
                    relaunch = true;
            }
        }

        return new ApplyUpdateArgs(isApply, target, parentPid, parentCt, expectedSha256, relaunch) { TargetSha256 = targetSha256 };
    }

    public static bool IsStrictlyInsideDirectory(string candidatePath, string rootDir)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(rootDir))
            return false;
        if (!Path.IsPathRooted(candidatePath) || !Path.IsPathRooted(rootDir))
            return false;

        string fullCandidate = Path.GetFullPath(candidatePath);
        string fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
        return fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) &&
               fullCandidate.Length > fullRoot.Length;
    }

    public static bool IsLocalDriveAbsolutePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }
        try
        {
            if (!Path.IsPathFullyQualified(trimmed) || trimmed.IndexOf(':', 2) >= 0)
                return false;
            string full = Path.GetFullPath(trimmed);
            string? root = Path.GetPathRoot(full);
            return !string.IsNullOrEmpty(root) &&
                   root.Length == 3 &&
                   char.IsLetter(root[0]) &&
                   root[1] == ':' &&
                   root[2] == '\\';
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsLocalDestination(string? path, Func<string, DriveType>? getDriveType = null)
    {
        if (!IsLocalDriveAbsolutePath(path)) return false;
        try
        {
            string root = Path.GetPathRoot(path!)!;
            var type = getDriveType != null ? getDriveType(root) : new DriveInfo(root).DriveType;
            return type is DriveType.Fixed or DriveType.Removable or DriveType.Ram;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public static void EnsureNoReparsePointInChain(string fullPath)
    {
        if (!IsLocalDriveAbsolutePath(fullPath))
            throw new InvalidOperationException("路径必须为本地驱动器绝对路径（拒绝 UNC 与设备路径）");

        string normalized = Path.GetFullPath(fullPath);
        string root = Path.GetPathRoot(normalized)!;

        string relative = normalized[root.Length..];
        string[] segments = relative.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        string cursor = root;
        foreach (string seg in segments)
        {
            cursor = Path.Combine(cursor, seg);
            try
            {
                FileAttributes attrs = File.GetAttributes(cursor);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException($"拒绝访问符号链接或重解析点：{cursor}");
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    public static bool VerifyTargetCoreSpecIdentity(string targetExePath) => ReadVersion(targetExePath) != null;

    internal static string? ReadVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!(string.Equals(info.ProductName, "CoreSpec", StringComparison.OrdinalIgnoreCase) ||
                  info.ProductName?.StartsWith("CoreSpec ", StringComparison.OrdinalIgnoreCase) == true) ||
                !(string.Equals(info.OriginalFilename, "CoreSpec.dll", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(info.OriginalFilename, "CoreSpec.exe", StringComparison.OrdinalIgnoreCase)) ||
                info.FilePrivatePart != 0 || string.IsNullOrWhiteSpace(info.FileVersion))
                return null;
            return FormattableString.Invariant($"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    public static int ExecuteApplyUpdate(string[] args)
    {
        string? target = ParseApplyArgs(args).TargetExePath;
        int result = target != null && !IsLocalDestination(target) ? 32 : ExecuteApplyUpdateCore(args, ReadVersion);
        if (result != 0)
        {
            string reason = result switch
            {
                32 => "更新仅支持本地磁盘上的程序",
                35 => "无法识别核鉴程序或版本",
                36 => "更新包校验失败",
                37 => "替换未完成，请检查程序目录权限和文件占用",
                38 => "未能确认原程序已退出",
                40 => "原程序或安装记录已变化",
                41 => "目标版本不低于更新包版本",
                42 => "未能恢复全部文件，请核对程序目录中的 .bak 备份",
                43 => "新程序未能启动，已恢复旧版",
                _ => "更新参数、程序路径或文件访问异常"
            };
            try { new BoundedLogger().Warn("Update", $"自动更新失败 ({result})：{reason}"); } catch { }
        }
        return result;
    }

    internal static int ExecuteApplyUpdateCore(
        string[] args,
        Func<string, string?> readVersion,
        string? currentExeOverride = null,
        string? updatesStageRootOverride = null,
        Action<string, string>? relauncher = null,
        uint parentWaitTimeoutMs = 15000,
        string? installRootOverride = null,
        Func<uint, long, uint, bool>? waitForParent = null)
    {
        try
        {
            var parsed = ParseApplyArgs(args);
            if (!parsed.IsApplyUpdate ||
                string.IsNullOrWhiteSpace(parsed.TargetExePath) ||
                string.IsNullOrWhiteSpace(parsed.ExpectedSha256) ||
                !Sha256HexRegex.IsMatch(parsed.ExpectedSha256) ||
                (parsed.TargetSha256 != null && !Sha256HexRegex.IsMatch(parsed.TargetSha256)) ||
                ((parsed.ParentPid > 0) != (parsed.ParentCreateTime > 0)))
            {
                return 31;
            }

            string? currentExe = string.IsNullOrWhiteSpace(currentExeOverride)
                ? Environment.ProcessPath
                : currentExeOverride;
            if (!IsLocalDriveAbsolutePath(currentExe) || !IsLocalDriveAbsolutePath(parsed.TargetExePath))
                return 32;

            string stageRoot = string.IsNullOrWhiteSpace(updatesStageRootOverride)
                ? CoreSpecPaths.UpdatesStageDir
                : Path.GetFullPath(updatesStageRootOverride);
            if (!IsLocalDriveAbsolutePath(stageRoot))
                return 32;

            string currentFull = Path.GetFullPath(currentExe!);
            string targetFull = Path.GetFullPath(parsed.TargetExePath);

            // 1. Updater executable MUST reside strictly inside %LOCALAPPDATA%\Lixing\CoreSpec\updates\
            if (!IsStrictlyInsideDirectory(currentFull, stageRoot))
                return 33;

            // 2. Reject ReparsePoint across the full parent chain and files of both paths
            EnsureNoReparsePointInChain(stageRoot);
            EnsureNoReparsePointInChain(currentFull);
            EnsureNoReparsePointInChain(targetFull);

            // 3. Target must be an existing absolute .exe, distinct from updater, and a genuine CoreSpec PE
            if (!targetFull.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(currentFull, targetFull, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(targetFull) ||
                !File.Exists(currentFull))
            {
                return 34;
            }

            using var source = File.Open(currentFull, FileMode.Open, FileAccess.Read, FileShare.Read);
            string? nextVersion = readVersion(currentFull);
            string oldHash;
            ReceiptChange? receipt;
            using (var target = File.Open(targetFull, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                string? oldVersion = readVersion(targetFull);
                if (oldVersion == null || nextVersion == null)
                    return 35;
                if (ReleaseUpdateService.CompareVersion(nextVersion, oldVersion) <= 0)
                    return 41;
                oldHash = ReleaseUpdateService.ComputeStreamSha256(target);
                // 2.0.1 does not forward a digest. Bind its target before waiting as well.
                if (parsed.TargetSha256 != null && parsed.TargetSha256 != oldHash)
                    return 40;
                receipt = ReadReceiptChange(targetFull, installRootOverride, oldVersion, oldHash,
                                            nextVersion, parsed.ExpectedSha256);
            }

            if (parsed.ParentPid > 0 &&
                (parsed.ParentPid == (uint)Environment.ProcessId ||
                 !(waitForParent ?? WaitForVerifiedParentExit)(parsed.ParentPid, parsed.ParentCreateTime, parentWaitTimeoutMs)))
                return 38;

            EnsureNoReparsePointInChain(currentFull);
            EnsureNoReparsePointInChain(targetFull);
            return ReplaceAndRelaunch(source, targetFull, oldHash, parsed.ExpectedSha256, receipt,
                                      parsed.Relaunch ? relauncher ?? LaunchUpdatedApp : null);
        }
        catch
        {
            return 39;
        }
    }

    public static void TryScheduleCleanupStage(string stagedExePath, string? updatesStageRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(stagedExePath)) return;
        _ = Task.Run(() => TryCleanupUpdateStage(stagedExePath, updatesStageRootOverride));
    }

    public static bool TryCleanupUpdateStage(string stagedExePath, string? updatesStageRootOverride = null)
    {
        try
        {
            string stageRoot = string.IsNullOrWhiteSpace(updatesStageRootOverride)
                ? CoreSpecPaths.UpdatesStageDir
                : Path.GetFullPath(updatesStageRootOverride);
            string fullStage = Path.GetFullPath(stagedExePath);

            if (!IsStrictlyInsideDirectory(fullStage, stageRoot))
                return false;

            EnsureNoReparsePointInChain(stageRoot);
            EnsureNoReparsePointInChain(fullStage);

            for (int i = 0; i < 25; i++)
            {
                if (!File.Exists(fullStage)) break;
                try
                {
                    File.Delete(fullStage);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(200);
                }
            }

            string? parentDir = Path.GetDirectoryName(fullStage);
            if (!string.IsNullOrEmpty(parentDir) &&
                IsStrictlyInsideDirectory(parentDir, stageRoot) &&
                Directory.Exists(parentDir))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(parentDir).Any())
                        Directory.Delete(parentDir, recursive: false);
                }
                catch
                {
                }
            }

            return !File.Exists(fullStage);
        }
        catch
        {
            return false;
        }
    }

    private static bool WaitForVerifiedParentExit(uint parentPid, long parentCreateTime, uint timeoutMs)
    {
        if (parentCreateTime <= 0) return false;
        IntPtr hParent = Kernel32Api.OpenProcess(
            NativeConstants.SYNCHRONIZE | NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            parentPid);
        if (hParent == IntPtr.Zero)
            return System.Runtime.InteropServices.Marshal.GetLastWin32Error() == NativeConstants.ERROR_INVALID_PARAMETER;
        try
        {
            if (!Kernel32Api.GetProcessTimes(hParent, out var ct, out _, out _, out _))
                return false;
            if (ct.ToInt64() != parentCreateTime)
            {
                return true; // Original parent already exited and PID was reused
            }
            uint waitResult = Kernel32Api.WaitForSingleObject(hParent, timeoutMs);
            return waitResult == 0; // WAIT_OBJECT_0 only; WAIT_TIMEOUT / WAIT_FAILED => fail closed
        }
        finally
        {
            Kernel32Api.CloseHandle(hParent);
        }
    }
}
