using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using Xunit;

namespace CoreSpec.Tests;

public sealed class ReleaseUpdateServiceTests
{
    private static (RSA Key, byte[] CertDer, string CertSha256) CreateTempSelfSignedRsa3072Cert(
        DateTimeOffset? notBefore = null,
        DateTimeOffset? notAfter = null)
    {
        var rsa = RSA.Create(3072);
        var req = new CertificateRequest(
            "CN=CoreSpec Test Release Signer",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));

        DateTimeOffset start = notBefore ?? DateTimeOffset.UtcNow.AddDays(-1);
        DateTimeOffset end = notAfter ?? DateTimeOffset.UtcNow.AddDays(30);
        using X509Certificate2 cert = req.CreateSelfSigned(start, end);
        byte[] der = cert.Export(X509ContentType.Cert);
        return (rsa, der, ReleaseUpdateService.Sha256Hex(der));
    }

    private static (byte[] ManifestBytes, byte[] SigBytes) BuildSignedManifest(
        RSA key,
        string version = "2.1.0",
        string appId = "corespec",
        string repo = "Cormor/CoreSpec",
        string platform = "win32",
        string arch = "x64",
        string channel = "stable",
        string artifactKind = "portable",
        string? artifactName = null,
        byte[]? payload = null,
        object[]? releaseNotes = null)
    {
        byte[] body = payload ?? Encoding.UTF8.GetBytes("dummy-corespec-portable-payload");
        string name = artifactName ?? $"CoreSpec-v{version}-win-x64.exe";
        string sha = ReleaseUpdateService.Sha256Hex(body);
        object manifestObj = new
        {
            schema = 2,
            appId,
            repo,
            platform,
            arch,
            channel,
            version,
            artifacts = new object[]
            {
                new { kind = artifactKind, name, size = body.Length, sha256 = sha }
            },
            releaseNotes = releaseNotes ?? new object[]
            {
                new { version = "2.0.0", notes = "Initial public release" },
                new { version, notes = $"Release {version} improvements" }
            }
        };
        byte[] manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifestObj));
        byte[] sigBytes = key.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return (manifestBytes, sigBytes);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public ConcurrentQueue<string> RequestedUrls { get; } = new();

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUrls.Enqueue(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(_responder(request));
        }
    }

    private static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"CoreSpec-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void EmbeddedCertificate_MatchesPinnedFingerprintAndSelfSignedChain()
    {
        byte[] certBytes = ReleaseUpdateService.LoadEmbeddedCertificateBytes();
        Assert.Equal(ReleaseUpdateService.EmbeddedCertificateSha256, ReleaseUpdateService.Sha256Hex(certBytes));

        using var cert = ReleaseUpdateService.LoadAndValidateCertificate(certBytes);
        Assert.Equal(cert.SubjectName.RawData, cert.IssuerName.RawData);
        using RSA? rsa = cert.GetRSAPublicKey();
        Assert.NotNull(rsa);
        Assert.True(rsa!.KeySize >= 3072);

        // Wrong fingerprint must fail closed
        Assert.Throws<CryptographicException>(() =>
            ReleaseUpdateService.LoadAndValidateCertificate(certBytes, new string('0', 64)));

        // Expired timestamp must fail closed
        Assert.Throws<CryptographicException>(() =>
            ReleaseUpdateService.LoadAndValidateCertificate(certBytes, ReleaseUpdateService.EmbeddedCertificateSha256, cert.NotAfter.ToUniversalTime().AddMinutes(5)));
    }

    [Fact]
    public void VerifyManifest_TempRsa3072_ValidatesAndRejectsTamperingOrIdentityMismatch()
    {
        var (key, certDer, certSha) = CreateTempSelfSignedRsa3072Cert();
        using (key)
        {
            var (manifestBytes, sigBytes) = BuildSignedManifest(key, version: "2.1.0");
            var parsed = ReleaseUpdateService.VerifyManifest(manifestBytes, sigBytes, certDer, "2.1.0", certSha);
            Assert.Equal(2, parsed.Schema);
            Assert.Equal("2.1.0", parsed.Version);
            Assert.Single(parsed.Artifacts);
            Assert.Equal("portable", parsed.Artifacts[0].Kind);

            // Tampered manifest byte must fail signature verification
            byte[] tampered = (byte[])manifestBytes.Clone();
            tampered[^2] ^= 0x01;
            Assert.Throws<CryptographicException>(() =>
                ReleaseUpdateService.VerifyManifest(tampered, sigBytes, certDer, "2.1.0", certSha));

            // Wrong appId
            var (badApp, badAppSig) = BuildSignedManifest(key, appId: "otherapp");
            Assert.Throws<InvalidDataException>(() =>
                ReleaseUpdateService.VerifyManifest(badApp, badAppSig, certDer, "2.1.0", certSha));

            // Wrong repo
            var (badRepo, badRepoSig) = BuildSignedManifest(key, repo: "Evil/CoreSpec");
            Assert.Throws<InvalidDataException>(() =>
                ReleaseUpdateService.VerifyManifest(badRepo, badRepoSig, certDer, "2.1.0", certSha));

            // Wrong arch
            var (badArch, badArchSig) = BuildSignedManifest(key, arch: "arm64");
            Assert.Throws<InvalidDataException>(() =>
                ReleaseUpdateService.VerifyManifest(badArch, badArchSig, certDer, "2.1.0", certSha));

            // Wrong kind (non-portable)
            var (badKind, badKindSig) = BuildSignedManifest(key, artifactKind: "setup");
            Assert.Throws<InvalidDataException>(() =>
                ReleaseUpdateService.VerifyManifest(badKind, badKindSig, certDer, "2.1.0", certSha));

            // Missing target version in releaseNotes
            var (missingNotes, missingNotesSig) = BuildSignedManifest(
                key,
                version: "2.1.0",
                releaseNotes: new object[] { new { version = "2.0.0", notes = "only 2.0.0" } });
            Assert.Throws<InvalidDataException>(() =>
                ReleaseUpdateService.VerifyManifest(missingNotes, missingNotesSig, certDer, "2.1.0", certSha));
        }
    }

    [Theory]
    [InlineData("https://api.github.com/repos/Cormor/CoreSpec/releases/latest", true, true)]
    [InlineData("https://api.github.com/repos/Cormor/CoreSpec/releases/assets/123456", true, true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/foo", false, true)]
    [InlineData("https://release-assets.githubusercontent.com/bar?token=1", false, true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/foo", true, false)]
    [InlineData("https://github.com/Cormor/CoreSpec/releases/download/v2.1.0/CoreSpec-v2.1.0-win-x64.exe", false, false)]
    [InlineData("http://api.github.com/repos/Cormor/CoreSpec/releases/latest", true, false)]
    [InlineData("https://api.github.com:8443/repos/Cormor/CoreSpec/releases/latest", true, false)]
    [InlineData("https://user:pass@api.github.com/repos/Cormor/CoreSpec/releases/latest", true, false)]
    [InlineData("https://api.github.com/repos/Cormor/CoreSpec/releases/latest#frag", true, false)]
    [InlineData("https://api.github.com/repos/Cormor/CoreSpec/releases/assets/0", true, false)]
    [InlineData("https://evil.example.com/payload.exe", false, false)]
    public void ValidateRequestUri_EnforcesStrictWhitelist(string url, bool initial, bool expectedOk)
    {
        if (expectedOk)
        {
            Uri uri = ReleaseUpdateService.ValidateRequestUri(url, initial);
            Assert.Equal("https", uri.Scheme);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => ReleaseUpdateService.ValidateRequestUri(url, initial));
        }
    }

    [Theory]
    [InlineData("https://github.com/Cormor/CoreSpec/releases", true)]
    [InlineData("https://github.com/Cormor/CoreSpec/releases/tag/v2.0.0", true)]
    [InlineData("https://github.com/Cormor/CoreSpec/releases/latest", true)]
    [InlineData("http://github.com/Cormor/CoreSpec/releases", false)]
    [InlineData("https://github.com/Other/CoreSpec/releases", false)]
    [InlineData("https://user@github.com/Cormor/CoreSpec/releases", false)]
    [InlineData("https://github.com/Cormor/CoreSpec/releases/tag/v2.0.0\r\n", false)]
    [InlineData("https://github.com/Cormor/CoreSpec/releases/../issues", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    public void TryValidateReleaseUrl_EnforcesStrictReleaseWhitelist(string url, bool expectedOk)
    {
        bool ok = ReleaseUpdateService.TryValidateReleaseUrl(url, out string normalized);
        Assert.Equal(expectedOk, ok);
        if (expectedOk) Assert.StartsWith("https://github.com/Cormor/CoreSpec/releases", normalized, StringComparison.Ordinal);
    }

    [Fact]
    public void RecordTrust_PreventsDowngradeAndSameVersionHashMutation_WhileIdempotentOnSameHash()
    {
        string trustDir = CreateTempDir("trust");
        try
        {
            byte[] m210 = Encoding.UTF8.GetBytes("{\"version\":\"2.1.0\",\"a\":1}");
            byte[] m210Mutated = Encoding.UTF8.GetBytes("{\"version\":\"2.1.0\",\"a\":2}");
            byte[] m200 = Encoding.UTF8.GetBytes("{\"version\":\"2.0.0\"}");

            // First record succeeds
            ReleaseUpdateService.RecordTrust(trustDir, "2.1.0", m210);
            // Idempotent same version & same manifest succeeds
            ReleaseUpdateService.RecordTrust(trustDir, "2.1.0", m210);
            // Same version & different manifest MUST throw and NEVER overwrite
            Assert.Throws<InvalidOperationException>(() => ReleaseUpdateService.RecordTrust(trustDir, "2.1.0", m210Mutated));
            Assert.Equal(
                ReleaseUpdateService.Sha256Hex(m210),
                File.ReadAllText(Path.Combine(trustDir, "2.1.0.sha256")).Trim());
            // Older version MUST throw (anti-downgrade)
            Assert.Throws<InvalidOperationException>(() => ReleaseUpdateService.RecordTrust(trustDir, "2.0.0", m200));
        }
        finally
        {
            if (Directory.Exists(trustDir)) Directory.Delete(trustDir, true);
        }
    }

    [Fact]
    public async Task EndToEnd_CheckDownloadAndPrepareApply_VerifiesSignatureRedirectAndStagedHash()
    {
        string tempRoot = CreateTempDir("e2e-update");
        string trustDir = Path.Combine(tempRoot, "trust");
        string stageDir = Path.Combine(tempRoot, "updates");
        string targetDir = Path.Combine(tempRoot, "app");
        Directory.CreateDirectory(targetDir);
        string fakeTargetExe = Path.Combine(targetDir, "CoreSpec.exe");
        File.WriteAllBytes(fakeTargetExe, Encoding.UTF8.GetBytes("old-corespec-binary"));

        try
        {
            var (key, certDer, certSha) = CreateTempSelfSignedRsa3072Cert();
            using (key)
            {
                byte[] newExePayload = Encoding.UTF8.GetBytes("new-corespec-v2.1.0-binary-content");
                var (manifestBytes, sigBytes) = BuildSignedManifest(key, version: "2.1.0", payload: newExePayload);

                string releaseJson = JsonSerializer.Serialize(new
                {
                    draft = false,
                    prerelease = false,
                    tag_name = "v2.1.0",
                    body = "GitHub release body",
                    assets = new object[]
                    {
                        new
                        {
                            id = 101L,
                            name = ReleaseUpdateService.ManifestAssetName,
                            size = manifestBytes.Length,
                            browser_download_url = "https://github.com/Cormor/CoreSpec/releases/download/v2.1.0/lixing-update-manifest.json"
                        },
                        new
                        {
                            id = 102L,
                            name = ReleaseUpdateService.SignatureAssetName,
                            size = sigBytes.Length,
                            browser_download_url = "https://github.com/Cormor/CoreSpec/releases/download/v2.1.0/lixing-update-manifest.sig"
                        },
                        new
                        {
                            id = 103L,
                            name = "CoreSpec-v2.1.0-win-x64.exe",
                            size = newExePayload.Length,
                            browser_download_url = "https://github.com/Cormor/CoreSpec/releases/download/v2.1.0/CoreSpec-v2.1.0-win-x64.exe"
                        }
                    }
                });

                HttpResponseMessage Responder(HttpRequestMessage req)
                {
                    string url = req.RequestUri!.AbsoluteUri;
                    if (url.EndsWith("/releases/latest", StringComparison.Ordinal))
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(releaseJson)) };
                    if (url.EndsWith("/releases/assets/101", StringComparison.Ordinal))
                    {
                        var r = new HttpResponseMessage(HttpStatusCode.Found);
                        r.Headers.Location = new Uri("https://objects.githubusercontent.com/test/manifest.json");
                        return r;
                    }
                    if (url == "https://objects.githubusercontent.com/test/manifest.json")
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifestBytes) };
                    if (url.EndsWith("/releases/assets/102", StringComparison.Ordinal))
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(sigBytes) };
                    if (url.EndsWith("/releases/assets/103", StringComparison.Ordinal))
                    {
                        var r = new HttpResponseMessage(HttpStatusCode.Found);
                        r.Headers.Location = new Uri("https://release-assets.githubusercontent.com/test/CoreSpec.exe");
                        return r;
                    }
                    if (url == "https://release-assets.githubusercontent.com/test/CoreSpec.exe")
                    {
                        var content = new ByteArrayContent(newExePayload);
                        content.Headers.ContentLength = newExePayload.Length;
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
                    }
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                var svc = new ReleaseUpdateService(
                    currentVersion: "2.0.0",
                    certificateBytes: certDer,
                    expectedCertSha256: certSha,
                    trustDir: trustDir,
                    stageRootDir: stageDir,
                    handlerFactory: () => new StubHttpMessageHandler(Responder));

                var check = await svc.CheckForUpdatesAsync();
                Assert.True(check.Verified);
                Assert.True(check.Available);
                Assert.True(check.CanDownload);
                Assert.Equal("2.1.0", check.LatestVersion);
                Assert.Equal("CoreSpec-v2.1.0-win-x64.exe", check.AssetName);
                Assert.Single(check.History);
                Assert.Equal(2, check.VersionHistory.Count);

                long lastBytes = 0;
                var dl = await svc.DownloadUpdateAsync((got, _) => lastBytes = got);
                Assert.Equal(newExePayload.Length, lastBytes);
                Assert.True(File.Exists(dl.StagedPath));

                var checkedAgain = await svc.CheckForUpdatesAsync();
                Assert.True(checkedAgain.CanApply);
                Assert.False(checkedAgain.CanDownload);
                Assert.Null(checkedAgain.StagedPath);
                await Assert.ThrowsAsync<InvalidOperationException>(() => svc.DownloadUpdateAsync());

                Assert.Throws<InvalidDataException>(() => svc.PrepareApplyUpdate(fakeTargetExe, SelfUpdateApplier.ReadVersion));
                Assert.Throws<InvalidDataException>(() => svc.PrepareApplyUpdate(fakeTargetExe, _ => "2.2.0"));
                Assert.Throws<InvalidOperationException>(() => svc.PrepareApplyUpdate(fakeTargetExe, _ => "2.1.0"));
                var plan = svc.PrepareApplyUpdate(fakeTargetExe, path => path == fakeTargetExe ? "2.0.0" : "2.1.0");
                Assert.Equal(ReleaseUpdateService.Sha256Hex(File.ReadAllBytes(fakeTargetExe)), plan.TargetSha256);
                using (var verified = ReleaseUpdateService.OpenVerifiedUpdater(plan))
                {
                    Assert.Equal(0L, verified.Position);
                    Assert.Throws<IOException>(() => File.WriteAllText(dl.StagedPath, "do not overwrite"));
                }
                Assert.Equal(dl.StagedPath, plan.StagedExePath);
                Assert.Equal(fakeTargetExe, plan.TargetExePath);
                Assert.Equal(ReleaseUpdateService.Sha256Hex(newExePayload), plan.ExpectedSha256);

                // Tamper staged binary on disk -> PrepareApplyUpdate MUST fail closed
                File.WriteAllBytes(dl.StagedPath, Encoding.UTF8.GetBytes("tampered-payload-same-len-12345678"));
                Assert.Throws<InvalidDataException>(() => { using var invalid = ReleaseUpdateService.OpenVerifiedUpdater(plan); });
                Assert.Throws<InvalidDataException>(() => svc.PrepareApplyUpdate(fakeTargetExe, SelfUpdateApplier.ReadVersion));

                // A signed note-only change still changes the manifest identity.
                File.WriteAllBytes(dl.StagedPath, newExePayload);
                manifestBytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(manifestBytes)
                    .Replace("Initial public release", "Initial public Release", StringComparison.Ordinal));
                sigBytes = key.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                Assert.False((await svc.CheckForUpdatesAsync()).Verified);
                Assert.Throws<InvalidOperationException>(() => svc.PrepareApplyUpdate(fakeTargetExe, _ => "2.1.0"));
                // Simulate a fresh trust directory, isolating the in-memory reuse rule.
                File.Delete(Path.Combine(trustDir, "2.1.0.sha256"));
                var changed = await svc.CheckForUpdatesAsync();
                Assert.True(changed.Verified, changed.TrustError);
                Assert.True(changed.CanDownload);
                Assert.False(changed.CanApply);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    private const string ApiLatest = "https://api.github.com/repos/Cormor/CoreSpec/releases/latest";
    private const string ApiAsset = "https://api.github.com/repos/Cormor/CoreSpec/releases/assets/";
    private const string Releases = "https://github.com/Cormor/CoreSpec/releases/";
    private const string Manifest = ReleaseUpdateService.ManifestAssetName;
    private const string Signature = ReleaseUpdateService.SignatureAssetName;
    private const string Portable = "CoreSpec-v2.1.0-win-x64.exe";
    private const string LatestManifest = Releases + "latest/download/" + Manifest;
    private const string Pinned = Releases + "download/v2.1.0/";
    private const string CdnManifest = "https://objects.githubusercontent.com/release/manifest?token=stub";
    private const string CdnSignature = "https://objects.githubusercontent.com/release/signature";
    private const string CdnExe = "https://release-assets.githubusercontent.com/release/app?token=stub";

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.TryAddWithoutValidation("Location", location);
        return response;
    }

    private static HttpResponseMessage RateLimit(DateTimeOffset reset)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
        response.Headers.Add("X-RateLimit-Remaining", "0");
        response.Headers.Add("X-RateLimit-Reset", reset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        return response;
    }

    [Theory]
    [InlineData(403, null, null)]
    [InlineData(403, "Retry-After", "soon")]
    [InlineData(403, "X-RateLimit-Remaining", "1")]
    [InlineData(503, "Retry-After", "120")]
    public async Task ApiErrorsWithoutRateLimit_DoNotSwitchChannels(int status, string? header, string? value)
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)status);
            if (header != null) response.Headers.TryAddWithoutValidation(header, value);
            return response;
        });
        var service = new ReleaseUpdateService("2.0.0", handlerFactory: () => handler);
        var error = await Assert.ThrowsAnyAsync<HttpRequestException>(() => service.CheckForUpdatesAsync());
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Equal(ApiLatest, Assert.Single(handler.RequestedUrls));
    }

    [Fact]
    public async Task CancelledApiRequest_DoesNotSwitchChannels()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new StubHttpMessageHandler(_ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });
        var service = new ReleaseUpdateService("2.0.0", handlerFactory: () => handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CheckForUpdatesAsync(cancellation.Token));
        Assert.Equal(ApiLatest, Assert.Single(handler.RequestedUrls));
    }

    [Theory]
    [InlineData(301, Pinned + Manifest)]
    [InlineData(302, CdnManifest)]
    [InlineData(302, "https://github.com/Cormor/Another/releases/download/v2.1.0/" + Manifest)]
    [InlineData(302, Pinned + Signature)]
    [InlineData(302, Pinned + Manifest + "?extra=1")]
    [InlineData(302, Pinned + "other/../" + Manifest)]
    [InlineData(302, Releases + "download/v2.1.0-beta/" + Manifest)]
    [InlineData(302, Releases + "download/v2.1.0.1/" + Manifest)]
    [InlineData(302, Releases + "download/v2.%31.0/" + Manifest)]
    public async Task LatestManifest_OnlyFollowsExactRawReleaseLocation(int status, string location)
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri == ApiLatest) return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            var response = Redirect(location);
            response.StatusCode = (HttpStatusCode)status;
            return response;
        });
        var service = new ReleaseUpdateService("2.0.0", handlerFactory: () => handler);
        var error = await Record.ExceptionAsync(() => service.CheckForUpdatesAsync());
        Assert.True(error is InvalidOperationException or InvalidDataException or HttpRequestException, error?.ToString());
        Assert.Equal(new[] { ApiLatest, LatestManifest }, handler.RequestedUrls);
    }

    // Services in one test share a local signer, clock and trust directory, never real endpoints.
    internal sealed class OfflineRelease : IDisposable
    {
        private readonly byte[] _cert;
        private readonly string _fingerprint;
        private readonly string _root = CreateTempDir("offline-release");
        private readonly byte[] _manifest;
        private readonly byte[] _signature;
        private readonly byte[] _payload = Encoding.UTF8.GetBytes("signed portable payload");
        public string TrustDir => Path.Combine(_root, "trust");
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public ConcurrentQueue<string> Calls { get; } = new();
        public Func<string, HttpResponseMessage?> Override { get; set; } = _ => null;

        public OfflineRelease()
        {
            var (key, cert, fingerprint) = CreateTempSelfSignedRsa3072Cert();
            _cert = cert;
            _fingerprint = fingerprint;
            using (key)
                (_manifest, _signature) = BuildSignedManifest(key, payload: _payload);
        }

        public ReleaseUpdateService Service(string current = "2.0.0") =>
            new(current, _cert, _fingerprint, TrustDir, Path.Combine(_root, "stage"),
                () => new StubHttpMessageHandler(Respond), () => Now);

        private HttpResponseMessage Respond(HttpRequestMessage request)
        {
            string url = request.RequestUri!.AbsoluteUri;
            Calls.Enqueue(url);
            if (request.Headers.Authorization != null || request.Headers.Contains("Cookie"))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            if (Override(url) is { } response) return response;
            object Asset(long id, string name, byte[] data) =>
                new { id, name, size = data.Length, browser_download_url = Pinned + name };
            static HttpResponseMessage Bytes(byte[] data) =>
                new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
            return url switch
            {
                ApiLatest => Bytes(JsonSerializer.SerializeToUtf8Bytes(new
                {
                    draft = false, prerelease = false, tag_name = "v2.1.0",
                    assets = new[] { Asset(101, Manifest, _manifest), Asset(102, Signature, _signature), Asset(103, Portable, _payload) }
                })),
                LatestManifest => Redirect(Pinned + Manifest),
                Pinned + Manifest => Redirect(CdnManifest),
                Pinned + Portable => Redirect(CdnExe),
                ApiAsset + "101" or CdnManifest => Bytes(_manifest),
                ApiAsset + "102" or Pinned + Signature or CdnSignature => Bytes(_signature),
                ApiAsset + "103" or CdnExe => Bytes(_payload),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        }

        public void Dispose() => Directory.Delete(_root, true);
    }

    [Fact]
    public async Task RecheckRevokesImmediately_StaleCheckCannotRebind_AndNetworkRetryCanReuse()
    {
        using var release = new OfflineRelease();
        var service = release.Service();
        Assert.True((await service.CheckForUpdatesAsync()).CanDownload);
        var package = await service.DownloadUpdateAsync();
        var target = Path.Combine(Path.GetDirectoryName(release.TrustDir)!, "CoreSpec.exe");
        File.WriteAllText(target, "old");
        ApplyUpdatePlan Prepare() => service.PrepareApplyUpdate(target, path => path == target ? "2.0.0" : "2.1.0");
        Assert.Equal(package.StagedPath, Prepare().StagedExePath);

        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        release.Override = url =>
        {
            if (url != ApiLatest) return null;
            if (!entered.TrySetResult(true)) return new HttpResponseMessage(HttpStatusCode.BadGateway);
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return null;
        };
        var stale = Task.Run(() => service.CheckForUpdatesAsync());
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Throws<InvalidOperationException>(() => Prepare());
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadUpdateAsync());
            await Assert.ThrowsAsync<HttpRequestException>(() => service.CheckForUpdatesAsync());
        }
        finally { resume.Set(); }
        Assert.False((await stale).Verified);
        Assert.Throws<InvalidOperationException>(() => Prepare());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadUpdateAsync());

        release.Override = _ => null;
        release.Calls.Clear();
        Assert.True((await service.CheckForUpdatesAsync()).CanApply);
        Assert.Equal(package.StagedPath, Prepare().StagedExePath);
        Assert.DoesNotContain(ApiAsset + "103", release.Calls);
        Assert.True((await release.Service().CheckForUpdatesAsync()).CanDownload); // No directory scan.

        release.Override = url => url == ApiAsset + "102"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[384]) } : null;
        Assert.False((await service.CheckForUpdatesAsync()).Verified);
        Assert.Throws<InvalidOperationException>(() => Prepare());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadUpdateAsync());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("locked")]
    [InlineData("length")]
    [InlineData("digest")]
    public async Task UnusableLocalPackageLeavesVerifiedDownloadAvailable(string problem)
    {
        using var release = new OfflineRelease();
        var service = release.Service();
        Assert.True((await service.CheckForUpdatesAsync()).CanDownload);
        var package = await service.DownloadUpdateAsync();
        var path = package.StagedPath;
        if (problem == "missing") File.Delete(path);
        if (problem == "length") File.AppendAllText(path, "x");
        if (problem == "digest") File.WriteAllBytes(path, new byte[(int)package.Size]);
        using var held = problem == "locked" ? File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        var next = await service.CheckForUpdatesAsync();
        Assert.True(next.Verified, next.TrustError);
        Assert.True(next.CanDownload);
        Assert.False(next.CanApply);
        Assert.Throws<InvalidOperationException>(() => service.PrepareApplyUpdate(null, _ => "2.1.0"));
        var replacement = await service.DownloadUpdateAsync();
        Assert.NotEqual(path, replacement.StagedPath);
        Assert.Equal(problem != "missing", File.Exists(path));
        Assert.True((await service.CheckForUpdatesAsync()).CanApply);
    }

    [Fact]
    public async Task FailedStageCleansOnlyItsOwnNewFileAndEmptyPackageDirectory()
    {
        using var release = new OfflineRelease();
        var service = release.Service();
        Assert.True((await service.CheckForUpdatesAsync()).CanDownload);
        var stage = Path.Combine(Path.GetDirectoryName(release.TrustDir)!, "stage");
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.DownloadUpdateAsync((_, _) => cancel.Cancel(), cancel.Token));
        Assert.Empty(Directory.GetFileSystemEntries(stage));

        Task<UpdateCheckResult>? newer = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DownloadUpdateAsync((_, _) => { newer ??= service.CheckForUpdatesAsync(); }));
        Assert.True((await newer!).CanDownload);
        Assert.Empty(Directory.GetFileSystemEntries(stage));
        Assert.True((await service.CheckForUpdatesAsync()).CanDownload);

        string? occupied = null;
        release.Override = url =>
        {
            if (url != ApiAsset + "103") return null;
            occupied = Path.Combine(Directory.GetDirectories(stage).Single(), Portable);
            File.WriteAllText(occupied, "preexisting");
            return null;
        };
        await Assert.ThrowsAsync<IOException>(() => service.DownloadUpdateAsync());
        Assert.Equal("preexisting", File.ReadAllText(occupied!));

        release.Override = _ => null;
        string? sibling = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadUpdateAsync((_, _) =>
        {
            var dir = Directory.GetDirectories(stage).Single(d => d != Path.GetDirectoryName(occupied));
            sibling = Path.Combine(dir, "other.bak");
            File.WriteAllText(sibling, "preserve");
            throw new InvalidOperationException("test");
        }));
        Assert.Equal("preserve", File.ReadAllText(sibling!));
        Assert.Equal("preexisting", File.ReadAllText(occupied!));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(sibling!)!, Portable)));
    }

    [Fact]
    public async Task RateLimitedLatest_PinsAllAssets_AndRechecksApiOnlyAfterCooldown()
    {
        using var release = new OfflineRelease();
        var service = release.Service();
        var reset = release.Now.AddMinutes(15);
        release.Override = url => url == ApiLatest ? RateLimit(reset) : null;
        var check = await service.CheckForUpdatesAsync();
        Assert.True(check.Verified, check.TrustError);
        Assert.True(check.CanDownload);
        Assert.Equal("2.1.0", check.LatestVersion);
        var download = await service.DownloadUpdateAsync();
        Assert.Equal(check.AssetSha256, ReleaseUpdateService.Sha256Hex(File.ReadAllBytes(download.StagedPath)));
        Assert.Equal(new[] { ApiLatest, LatestManifest, Pinned + Manifest, CdnManifest, Pinned + Signature, Pinned + Portable, CdnExe }
            .OrderBy(s => s), release.Calls.OrderBy(s => s));

        release.Override = _ => null;
        release.Now = reset.AddSeconds(-2);
        release.Calls.Clear();
        Assert.True((await service.CheckForUpdatesAsync()).CanApply);
        Assert.Equal(LatestManifest, release.Calls.First());
        Assert.DoesNotContain(release.Calls, url => url.StartsWith(ApiAsset, StringComparison.Ordinal) || url == ApiLatest);
        release.Now = reset.AddSeconds(2);
        release.Calls.Clear();
        Assert.True((await service.CheckForUpdatesAsync()).CanApply);
        Assert.Equal(ApiLatest, release.Calls.First());
    }

    [Fact]
    public async Task AssetLimit_ReusesKnownTag_AndNeverTrustsChangedBytes()
    {
        using var release = new OfflineRelease();
        var service = release.Service();
        release.Override = url =>
        {
            if (url != ApiAsset + "101") return null;
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(3));
            return response;
        };
        var check = await service.CheckForUpdatesAsync();
        Assert.True(check.Verified, check.TrustError);
        Assert.Contains(Pinned + Manifest, release.Calls);
        Assert.DoesNotContain(LatestManifest, release.Calls);
        release.Now = release.Now.AddMinutes(2);
        release.Calls.Clear();
        release.Override = url => url == CdnExe
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[(int)check.AssetSize]) }
            : null;
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadUpdateAsync());
        Assert.Equal(new[] { Pinned + Portable, CdnExe }, release.Calls);
        release.Override = url => url == CdnExe
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[(int)check.AssetSize + 1]) }
            : null;
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadUpdateAsync());

        release.Calls.Clear();
        release.Override = url => url == ApiAsset + "103" ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) : null;
        var other = release.Service();
        Assert.True((await other.CheckForUpdatesAsync()).CanDownload);
        Assert.True(File.Exists((await other.DownloadUpdateAsync()).StagedPath));
        Assert.Contains(ApiAsset + "103", release.Calls);
        Assert.Contains(Pinned + Portable, release.Calls);
        Assert.DoesNotContain(LatestManifest, release.Calls);
    }

    [Fact]
    public async Task BadSignature_CdnThrottle_AndUnapprovedRedirect_DoNotOpenAnotherRoute()
    {
        using var release = new OfflineRelease();
        release.Override = url => url == ApiAsset + "102"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[384]) }
            : null;
        var badSignature = await release.Service().CheckForUpdatesAsync();
        Assert.False(badSignature.Verified);
        Assert.Contains(ApiAsset + "102", release.Calls);
        Assert.All(release.Calls, url => Assert.StartsWith("https://api.github.com/", url));

        release.Calls.Clear();
        release.Override = url => url switch
        {
            ApiAsset + "101" => Redirect(CdnManifest),
            CdnManifest => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            _ => null
        };
        Assert.False((await release.Service().CheckForUpdatesAsync()).Verified);
        Assert.Contains(CdnManifest, release.Calls);
        Assert.DoesNotContain(release.Calls, url => url.StartsWith(Releases, StringComparison.Ordinal));

        release.Calls.Clear();
        release.Override = url => url switch
        {
            ApiLatest => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            Pinned + Manifest => Redirect(ApiAsset + "101"),
            _ => null
        };
        Assert.False((await release.Service().CheckForUpdatesAsync()).Verified);
        Assert.Contains(Pinned + Manifest, release.Calls);
        Assert.DoesNotContain(ApiAsset + "101", release.Calls);
    }

    [Fact]
    public async Task RateLimitedLatest_RejectsInvalidSignatureAndSignedManifestForAnotherTag()
    {
        using var release = new OfflineRelease();
        var service = release.Service();
        release.Override = url => url switch
        {
            ApiLatest => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            Pinned + Signature => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[384]) },
            _ => null
        };
        Assert.False((await service.CheckForUpdatesAsync()).Verified);
        Assert.Contains(Pinned + Signature, release.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadUpdateAsync());

        const string otherTag = Releases + "download/v2.1.1/";
        release.Now = release.Now.AddSeconds(30);
        release.Calls.Clear();
        release.Override = url => url switch
        {
            LatestManifest => Redirect(otherTag + Manifest),
            otherTag + Manifest => Redirect(CdnManifest),
            otherTag + Signature => Redirect(CdnSignature),
            _ => null
        };
        var mismatch = await service.CheckForUpdatesAsync();
        Assert.False(mismatch.Verified);
        Assert.False(mismatch.CanDownload);
        Assert.Equal("2.1.1", mismatch.LatestVersion);
        Assert.DoesNotContain(ApiLatest, release.Calls);
        Assert.Contains(CdnManifest, release.Calls);
        Assert.Contains(CdnSignature, release.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadUpdateAsync());
    }

    [Fact]
    public async Task OlderSignedRelease_IsInformationalOnly_AndStillChecksTrustLedger()
    {
        using var release = new OfflineRelease();
        var service = release.Service("2.2.0");
        var older = await service.CheckForUpdatesAsync();
        Assert.True(older.Verified, older.TrustError);
        Assert.Equal("2.1.0", older.LatestVersion);
        Assert.False(older.Available);
        Assert.False(older.CanDownload);
        Assert.False(older.CanApply);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadUpdateAsync());
        string olderTrust = Path.Combine(release.TrustDir, "2.1.0.sha256");
        Assert.False(File.Exists(olderTrust));

        ReleaseUpdateService.RecordTrust(release.TrustDir, "2.2.0", new byte[] { 1 });
        release.Override = url => url == ApiLatest ? RateLimit(release.Now.AddMinutes(2)) : null;
        var rollback = await service.CheckForUpdatesAsync();
        Assert.False(rollback.Verified);
        Assert.False(rollback.CanDownload);
        Assert.False(string.IsNullOrWhiteSpace(rollback.TrustError));
        Assert.False(File.Exists(olderTrust));
    }

    [Fact]
    public void SelfUpdateApplier_EnforcesPathGuardsReparsePointAndAtomicSameDirSwap()
    {
        string tempRoot = CreateTempDir("apply-update");
        string stageRoot = Path.Combine(tempRoot, "updates");
        string pkgDir = Path.Combine(stageRoot, "package-2.1.0-test");
        string targetDir = Path.Combine(tempRoot, "install");
        Directory.CreateDirectory(pkgDir);
        Directory.CreateDirectory(targetDir);

        string stagedExe = Path.Combine(pkgDir, "CoreSpec-v2.1.0-win-x64.exe");
        string outsideExe = Path.Combine(tempRoot, "rogue.exe");
        string targetExe = Path.Combine(targetDir, "CoreSpec.exe");

        byte[] newBytes = Encoding.UTF8.GetBytes("verified-new-corespec-v2.1.0");
        byte[] oldBytes = Encoding.UTF8.GetBytes("old-corespec-v2.0.0");
        string expectedHash = ReleaseUpdateService.Sha256Hex(newBytes);

        File.WriteAllBytes(stagedExe, newBytes);
        File.WriteAllBytes(outsideExe, newBytes);
        File.WriteAllBytes(targetExe, oldBytes);

        try
        {
            string[] baseArgs =
            {
                "--apply-update",
                $"--target={targetExe}",
                "--parent-pid=0",
                "--parent-ct=0",
                $"--expected-sha256={expectedHash}",
                "--relaunch"
            };

            // 1. Updater outside updatesStageDir MUST fail (exit 33)
            Assert.Equal(33, SelfUpdateApplier.ExecuteApplyUpdateCore(
                baseArgs,
                currentExeOverride: outsideExe,
                updatesStageRootOverride: stageRoot,
                readVersion: path => path == targetExe ? "2.0.0" : "2.1.0"));

            // 2. Non-CoreSpec target identity MUST fail (exit 35)
            Assert.Equal(35, SelfUpdateApplier.ExecuteApplyUpdateCore(
                baseArgs,
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                readVersion: _ => null));

            // 3. Hash mismatch MUST fail (exit 36) and leave no .new.* residue
            string[] badHashArgs =
            {
                "--apply-update",
                $"--target={targetExe}",
                $"--expected-sha256={new string('a', 64)}"
            };
            Assert.Equal(36, SelfUpdateApplier.ExecuteApplyUpdateCore(
                badHashArgs,
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                readVersion: path => path == targetExe ? "2.0.0" : "2.1.0"));
            Assert.Single(Directory.GetFiles(targetDir));
            Assert.Equal(oldBytes, File.ReadAllBytes(targetExe));

            // 4. Junction/ReparsePoint in target path MUST fail closed (exit 39)
            string junctionDir = Path.Combine(tempRoot, "junction-target");
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionDir}\" \"{targetDir}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                p?.WaitForExit(5000);
            }
            if (Directory.Exists(junctionDir) &&
                (File.GetAttributes(junctionDir) & FileAttributes.ReparsePoint) != 0)
            {
                string[] junctionArgs =
                {
                    "--apply-update",
                    $"--target={Path.Combine(junctionDir, "CoreSpec.exe")}",
                    $"--expected-sha256={expectedHash}"
                };
                Assert.Equal(39, SelfUpdateApplier.ExecuteApplyUpdateCore(
                    junctionArgs,
                    currentExeOverride: stagedExe,
                    updatesStageRootOverride: stageRoot,
                    readVersion: path => path == targetExe ? "2.0.0" : "2.1.0"));
                Directory.Delete(junctionDir, recursive: false);
            }

            // 4b. UNC and Windows device paths MUST fail closed (exit 32) without SMB access
            Assert.False(SelfUpdateApplier.IsLocalDriveAbsolutePath("CoreSpec.exe"));
            Assert.False(SelfUpdateApplier.IsLocalDriveAbsolutePath(@"C:CoreSpec.exe"));
            Assert.False(SelfUpdateApplier.IsLocalDriveAbsolutePath(@"C:\CoreSpec.exe:hidden.exe"));
            Assert.False(SelfUpdateApplier.IsLocalDriveAbsolutePath(@"\\127.0.0.1\share\CoreSpec.exe"));
            Assert.False(SelfUpdateApplier.IsLocalDriveAbsolutePath(@"\\?\C:\CoreSpec.exe"));
            Assert.False(SelfUpdateApplier.IsLocalDriveAbsolutePath(@"\\.\C:\CoreSpec.exe"));
            Assert.Equal(32, SelfUpdateApplier.ExecuteApplyUpdateCore(
                new[] { "--apply-update", @"--target=\\127.0.0.1\share\CoreSpec.exe", $"--expected-sha256={expectedHash}" },
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                readVersion: path => path == targetExe ? "2.0.0" : "2.1.0"));
            Assert.Equal(32, SelfUpdateApplier.ExecuteApplyUpdateCore(
                new[] { "--apply-update", $@"--target=\\?\{targetExe}", $"--expected-sha256={expectedHash}" },
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                readVersion: path => path == targetExe ? "2.0.0" : "2.1.0"));

            // 4c. parentPid > 0 without valid parentCreateTime MUST fail closed (exit 31)
            Assert.Equal(31, SelfUpdateApplier.ExecuteApplyUpdateCore(
                new[] { "--apply-update", $"--target={targetExe}", "--parent-pid=999999", "--parent-ct=0", $"--expected-sha256={expectedHash}" },
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                readVersion: path => path == targetExe ? "2.0.0" : "2.1.0"));

            // 4d. Live parent still running past timeout MUST fail closed (exit 38) without overwriting target
            var sleeperPsi = new System.Diagnostics.ProcessStartInfo("ping.exe", "-n 6 127.0.0.1")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            using (var sleeper = System.Diagnostics.Process.Start(sleeperPsi))
            {
                Assert.NotNull(sleeper);
                try
                {
                    Assert.True(CoreSpec.Native.Kernel32Api.GetProcessTimes(sleeper!.Handle, out var sct, out _, out _, out _));
                    int timeoutRc = SelfUpdateApplier.ExecuteApplyUpdateCore(
                        new[]
                        {
                            "--apply-update",
                            $"--target={targetExe}",
                            $"--parent-pid={sleeper.Id}",
                            $"--parent-ct={sct.ToInt64()}",
                            $"--expected-sha256={expectedHash}"
                        },
                        currentExeOverride: stagedExe,
                        updatesStageRootOverride: stageRoot,
                        readVersion: path => path == targetExe ? "2.0.0" : "2.1.0",
                        parentWaitTimeoutMs: 120);
                    Assert.Equal(38, timeoutRc);
                    Assert.Equal(oldBytes, File.ReadAllBytes(targetExe));
                }
                finally
                {
                    try { if (!sleeper!.HasExited) sleeper.Kill(); } catch { }
                }
            }

            // 5. Valid atomic same-dir swap succeeds and triggers relauncher with cleanup arg
            string? relaunchedTarget = null;
            string? relaunchedStage = null;
            int rc = SelfUpdateApplier.ExecuteApplyUpdateCore(
                baseArgs,
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                readVersion: path => path == targetExe ? "2.0.0" : "2.1.0",
                relauncher: (t, s) => { relaunchedTarget = t; relaunchedStage = s; });

            Assert.Equal(0, rc);
            Assert.Equal(newBytes, File.ReadAllBytes(targetExe));
            Assert.Equal(targetExe, relaunchedTarget);
            Assert.Equal(stagedExe, relaunchedStage);
            Assert.Single(Directory.GetFiles(targetDir));

            // 6. Cleanup refuses paths outside stageRoot, and deletes valid staged file + empty pkgDir
            Assert.False(SelfUpdateApplier.TryCleanupUpdateStage(outsideExe, stageRoot));
            Assert.True(File.Exists(outsideExe));

            Assert.True(SelfUpdateApplier.TryCleanupUpdateStage(stagedExe, stageRoot));
            Assert.False(File.Exists(stagedExe));
            Assert.False(Directory.Exists(pkgDir));
            Assert.True(Directory.Exists(stageRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }
}
