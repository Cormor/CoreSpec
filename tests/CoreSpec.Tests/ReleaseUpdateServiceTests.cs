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
        public List<string> RequestedUrls { get; } = new();

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUrls.Add(request.RequestUri!.AbsoluteUri);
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

                var plan = svc.PrepareApplyUpdate(fakeTargetExe);
                Assert.Equal(dl.StagedPath, plan.StagedExePath);
                Assert.Equal(fakeTargetExe, plan.TargetExePath);
                Assert.Equal(ReleaseUpdateService.Sha256Hex(newExePayload), plan.ExpectedSha256);

                // Tamper staged binary on disk -> PrepareApplyUpdate MUST fail closed
                File.WriteAllBytes(dl.StagedPath, Encoding.UTF8.GetBytes("tampered-payload-same-len-12345678"));
                Assert.Throws<InvalidDataException>(() => svc.PrepareApplyUpdate(fakeTargetExe));
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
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
            Assert.Equal(33, SelfUpdateApplier.ExecuteApplyUpdate(
                baseArgs,
                currentExeOverride: outsideExe,
                updatesStageRootOverride: stageRoot,
                targetIdentityVerifier: _ => true));

            // 2. Non-CoreSpec target identity MUST fail (exit 35)
            Assert.Equal(35, SelfUpdateApplier.ExecuteApplyUpdate(
                baseArgs,
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                targetIdentityVerifier: _ => false));

            // 3. Hash mismatch MUST fail (exit 36) and leave no .new.* residue
            string[] badHashArgs =
            {
                "--apply-update",
                $"--target={targetExe}",
                $"--expected-sha256={new string('a', 64)}"
            };
            Assert.Equal(36, SelfUpdateApplier.ExecuteApplyUpdate(
                badHashArgs,
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                targetIdentityVerifier: _ => true));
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
                Assert.Equal(39, SelfUpdateApplier.ExecuteApplyUpdate(
                    junctionArgs,
                    currentExeOverride: stagedExe,
                    updatesStageRootOverride: stageRoot,
                    targetIdentityVerifier: _ => true));
                Directory.Delete(junctionDir, recursive: false);
            }

            // 4b. UNC and Windows device paths MUST fail closed (exit 32) without SMB access
            Assert.False(SelfUpdateApplier.IsLocalDriveAbsolutePath(@"\\127.0.0.1\share\CoreSpec.exe"));
            Assert.False(SelfUpdateApplier.IsLocalDriveAbsolutePath(@"\\?\C:\CoreSpec.exe"));
            Assert.False(SelfUpdateApplier.IsLocalDriveAbsolutePath(@"\\.\C:\CoreSpec.exe"));
            Assert.Equal(32, SelfUpdateApplier.ExecuteApplyUpdate(
                new[] { "--apply-update", @"--target=\\127.0.0.1\share\CoreSpec.exe", $"--expected-sha256={expectedHash}" },
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                targetIdentityVerifier: _ => true));
            Assert.Equal(32, SelfUpdateApplier.ExecuteApplyUpdate(
                new[] { "--apply-update", $@"--target=\\?\{targetExe}", $"--expected-sha256={expectedHash}" },
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                targetIdentityVerifier: _ => true));

            // 4c. parentPid > 0 without valid parentCreateTime MUST fail closed (exit 31)
            Assert.Equal(31, SelfUpdateApplier.ExecuteApplyUpdate(
                new[] { "--apply-update", $"--target={targetExe}", "--parent-pid=999999", "--parent-ct=0", $"--expected-sha256={expectedHash}" },
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                targetIdentityVerifier: _ => true));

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
                    int timeoutRc = SelfUpdateApplier.ExecuteApplyUpdate(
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
                        targetIdentityVerifier: _ => true,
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
            int rc = SelfUpdateApplier.ExecuteApplyUpdate(
                baseArgs,
                currentExeOverride: stagedExe,
                updatesStageRootOverride: stageRoot,
                targetIdentityVerifier: _ => true,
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
