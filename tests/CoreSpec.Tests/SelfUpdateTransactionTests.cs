using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using Xunit;

namespace CoreSpec.Tests;

public sealed class SelfUpdateTransactionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"CoreSpec-update-{Guid.NewGuid():N}");
    private string Install => Path.Combine(_root, "install");
    private string Stage => Path.Combine(_root, "updates");
    private string Updater => Path.Combine(Stage, "update.exe");
    private string Target => Path.Combine(_directory, "CoreSpec.exe");
    private string Receipt => Path.Combine(_directory, "version.json");
    private string _directory = "";
    private const string Old = "2.0.1 payload";
    private const string New = "2.1.0 payload";
    private static string Hash(string text) => ReleaseUpdateService.Sha256Hex(Encoding.UTF8.GetBytes(text));

    private void SetUp(string subdir = "app")
    {
        _directory = Path.Combine(Install, subdir);
        Directory.CreateDirectory(_directory);
        Directory.CreateDirectory(Stage);
        File.WriteAllText(Updater, New);
        File.WriteAllText(Target, Old);
        File.WriteAllText(Receipt, JsonSerializer.Serialize(new
        {
            name = "CoreSpec", executable = "CoreSpec.exe", version = "2.0.1",
            executableSha256 = Hash(Old).ToUpperInvariant(), source = "original", installedAt = "original",
            extra = new { note = "保留" }
        }), Encoding.UTF8);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private int Apply(string? originalHash = null, string next = "2.1.0",
                      Action? whileWaiting = null, Action? onLaunch = null)
    {
        var args = new List<string>
        {
            "--apply-update", $"--target={Target}", $"--expected-sha256={Hash(New).ToUpperInvariant()}",
            "--parent-pid=1", "--parent-ct=1", "--relaunch"
        };
        if (originalHash != null) args.Add($"--target-sha256={originalHash}");
        return SelfUpdateApplier.ExecuteApplyUpdateCore(
            args.ToArray(), path => path == Target ? "2.0.1" : next, Updater, Stage,
            relauncher: (_, _) => onLaunch?.Invoke(), installRootOverride: Install,
            waitForParent: (_, _, _) => { whileWaiting?.Invoke(); return true; });
    }

    [Theory]
    [InlineData(DriveType.Fixed, true)]
    [InlineData(DriveType.Removable, true)]
    [InlineData(DriveType.Ram, true)]
    [InlineData(DriveType.Network, false)]
    [InlineData(DriveType.Unknown, false)]
    [InlineData(DriveType.NoRootDirectory, false)]
    [InlineData(DriveType.CDRom, false)]
    public void AutomaticReplacementRequiresLocalDriveType(DriveType type, bool allowed)
    {
        string? queried = null;
        Assert.Equal(allowed, SelfUpdateApplier.IsLocalDestination(@"Z:\portable\CoreSpec.exe",
            root => { queried = root; return type; }));
        Assert.Equal(@"Z:\", queried);
        Assert.False(SelfUpdateApplier.IsLocalDestination(@"\\server\share\CoreSpec.exe",
            _ => throw new InvalidOperationException("UNC rejected before querying drive")));
    }

    [Fact]
    public void RelaunchPreservesCleanupAndDoesNotRepeatManualElevation()
    {
        SetUp();
        var start = SelfUpdateApplier.CreateRelaunchInfo(Target, Updater);
        Assert.Equal(Target, start.FileName);
        Assert.Equal(_directory, start.WorkingDirectory);
        Assert.True(start.CreateNoWindow);
        Assert.False(start.UseShellExecute);
        string[] args = start.ArgumentList.ToArray();
        Assert.Equal(Updater, SelfUpdateApplier.ExtractCleanupStageArg(args));
        Assert.Contains("--no-uac", args);
        Assert.False(AutoElevateEvaluator.ShouldAutoElevate(true, ElevationCapability.CanElevateSameUser, true, args));
        Assert.True(AutoElevateEvaluator.ShouldAutoElevate(true, ElevationCapability.CanElevateSameUser, true, Array.Empty<string>()));
    }

    [Fact]
    public void RealProductVersionResourceWorksWithRenamedPortableFile()
    {
        SetUp();
        string renamed = Path.Combine(_root, "核鉴.exe");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "CoreSpec.dll"), renamed);
        Assert.Equal(CoreSpec.Host.MainConsoleHost.AppVersion, SelfUpdateApplier.ReadVersion(renamed));
        Assert.Null(SelfUpdateApplier.ReadVersion(Path.Combine(AppContext.BaseDirectory, "CoreSpec.Control.dll")));
        Assert.Null(SelfUpdateApplier.ReadVersion(Target));
    }

    [Fact]
    public void RejectsWrongDigestAndNonIncreasingVersionBeforeWait()
    {
        SetUp();
        bool waited = false;
        Assert.Equal(31, Apply("not-sha256", whileWaiting: () => waited = true));
        Assert.Equal(40, Apply(Hash("wrong"), whileWaiting: () => waited = true));
        Assert.Equal(41, Apply(next: "2.0.1", whileWaiting: () => waited = true));
        Assert.Equal(41, Apply(next: "1.9.9", whileWaiting: () => waited = true));
        Assert.False(waited);
        Assert.Equal(Old, File.ReadAllText(Target));
        Assert.Equal(2, Directory.GetFiles(_directory).Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("app")]
    public void OnlyMatchingSameDirectoryReceiptIsAdvanced(string subdir)
    {
        SetUp(subdir);
        string sibling = Path.Combine(Install, subdir == "" ? "app" : "");
        Directory.CreateDirectory(sibling);
        string other = Path.Combine(sibling, "version.json");
        File.Copy(Receipt, other);
        byte[] snapshot = File.ReadAllBytes(other);
        bool launched = false;
        Assert.Equal(0, Apply(Hash(Old).ToUpperInvariant(), onLaunch: () => launched = true));
        Assert.True(launched);
        Assert.Equal(New, File.ReadAllText(Target));
        Assert.Equal(snapshot, File.ReadAllBytes(other));
        using var doc = JsonDocument.Parse(File.ReadAllText(Receipt));
        Assert.Equal("2.1.0", doc.RootElement.GetProperty("version").GetString());
        Assert.Equal(Hash(New), doc.RootElement.GetProperty("executableSha256").GetString());
        Assert.Equal("保留", doc.RootElement.GetProperty("extra").GetProperty("note").GetString());
        Assert.Equal(2, Directory.GetFiles(_directory).Length);
    }

    [Theory]
    [InlineData("portable")]
    [InlineData("unknown")]
    [InlineData("missing")]
    [InlineData("mismatch")]
    public void LegacyHandoffNeverOwnsArbitrarySidecars(string scenario)
    {
        SetUp(scenario == "portable" ? "other" : "app");
        if (scenario == "missing") File.Delete(Receipt);
        if (scenario == "unknown") File.WriteAllText(Receipt, "private");
        if (scenario == "mismatch")
            File.WriteAllText(Receipt, File.ReadAllText(Receipt).Replace(Hash(Old).ToUpperInvariant(), Hash("other")));
        byte[]? original = File.Exists(Receipt) ? File.ReadAllBytes(Receipt) : null;
        Assert.Equal(0, Apply());
        Assert.Equal(New, File.ReadAllText(Target));
        if (original == null) Assert.False(File.Exists(Receipt));
        else Assert.Equal(original, File.ReadAllBytes(Receipt));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ParentWaitRacePreservesExternalChangeAndRestoresAnyEarlierSwap(bool changeExe)
    {
        SetUp();
        string changed = changeExe ? Target : Receipt;
        string unchanged = changeExe ? Receipt : Target;
        byte[] before = File.ReadAllBytes(unchanged);
        bool launched = false;
        Assert.Equal(40, Apply(whileWaiting: () => File.WriteAllText(changed, "external"), onLaunch: () => launched = true));
        Assert.False(launched);
        Assert.Equal("external", File.ReadAllText(changed));
        Assert.Equal(before, File.ReadAllBytes(unchanged));
        Assert.Equal(2, Directory.GetFiles(_directory).Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LaunchFailureRollsBackWithoutClobberingLaterChanges(bool externalChange)
    {
        SetUp();
        byte[] before = File.ReadAllBytes(Receipt);
        int rc = Apply(onLaunch: () =>
        {
            if (externalChange) File.WriteAllText(Receipt, "external");
            throw new IOException("simulated process creation failure");
        });
        Assert.Equal(Old, File.ReadAllText(Target));
        if (externalChange)
        {
            Assert.Equal(42, rc);
            Assert.Equal("external", File.ReadAllText(Receipt));
            Assert.Equal(before, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_directory, "*.bak"))));
        }
        else
        {
            Assert.Equal(43, rc);
            Assert.Equal(before, File.ReadAllBytes(Receipt));
            Assert.Equal(2, Directory.GetFiles(_directory).Length);
        }
    }

    [Fact]
    public void BusyDestinationKeepsExistingLeaseAndOriginalFiles()
    {
        SetUp();
        string path = Path.Combine(_directory, ".corespec-build.lock");
        File.WriteAllText(path, "existing");
        Assert.Throws<InvalidOperationException>(() => ReleaseUpdateService.ProbeDirectoryWritable(_directory, Updater));
        Assert.Equal(37, Apply());
        Assert.Equal(Old, File.ReadAllText(Target));
        Assert.Equal("existing", File.ReadAllText(path));
    }
}
