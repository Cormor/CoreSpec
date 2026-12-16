using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using Xunit;

namespace CoreSpec.Tests;

public sealed class SettingsRecoveryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"CoreSpec-settings-{Guid.NewGuid():N}");
    private readonly string _file;
    private readonly SettingsStore _store;

    public SettingsRecoveryTests()
    {
        Directory.CreateDirectory(_directory);
        _file = Path.Combine(_directory, "settings.json");
        _store = new SettingsStore(_file);
    }

    public void Dispose() => Directory.Delete(_directory, true);

    [Fact]
    public void UnchangedSettingsDoNotReplaceTheFile()
    {
        _store.Save(new AppSettings { TrayStyle = "matrix" });
        var original = File.ReadAllBytes(_file);
        File.SetLastWriteTimeUtc(_file, new DateTime(2009, 8, 7, 6, 5, 4, DateTimeKind.Utc));
        var stamp = File.GetLastWriteTimeUtc(_file);
        var same = _store.UpdateWithResult(s => s.TrayStyle = "matrix");
        Assert.Equal(SettingsWriteStatus.Saved, same.Status);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(_file));
        Assert.Equal(original, File.ReadAllBytes(_file));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"sampleIntervalMs\":\"wrong-type\"}")]
    [InlineData("{\"palette\":\"gold\",\"theme\":\"light\",\"tablePrefsVersion\":3}")]
    public void ProtectedOriginalSurvivesLoadUpdatesAndSaveUntilRepaired(string content)
    {
        File.WriteAllText(_file, content, Encoding.UTF8);
        var bytes = File.ReadAllBytes(_file);
        _store.Load();
        Assert.True(_store.IsSessionOnly);
        _store.Update(s => s.TrayStyle = "matrix", out bool persisted);
        Assert.False(persisted);
        _store.Update(s => s.Workspace.ProcessSearch = "temporary");
        var session = _store.Load();
        Assert.Equal("matrix", session.TrayStyle);
        Assert.Equal("temporary", session.Workspace.ProcessSearch);
        _store.Save(session);
        Assert.Equal(bytes, File.ReadAllBytes(_file));
        Assert.Single(Directory.GetFiles(_directory));

        File.WriteAllText(_file, "{\"trayStyle\":\"rings\",\"workspace\":{\"processSearch\":\"repaired\"}}");
        var restored = _store.Load();
        Assert.False(_store.IsSessionOnly);
        Assert.Equal("rings", restored.TrayStyle);
        Assert.Equal("repaired", restored.Workspace.ProcessSearch);
        _store.Update(s => s.Workspace.FlyoutPinned = true, out persisted);
        Assert.True(persisted);
        var saved = new SettingsStore(_file).Load();
        Assert.Equal("repaired", saved.Workspace.ProcessSearch);
        Assert.True(saved.Workspace.FlyoutPinned);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BrokenEncodingDoesNotBecomeAReplacementCharacterOnDisk(bool bom)
    {
        var original = (bom ? Encoding.UTF8.GetPreamble() : Array.Empty<byte>())
            .Concat(Encoding.UTF8.GetBytes("{\"theme\":\""))
            .Append((byte)0xff)
            .Concat(Encoding.UTF8.GetBytes("\"}")).ToArray();
        File.WriteAllBytes(_file, original);
        _store.Update(s => s.Workspace.FlyoutPinned = true, out bool saved);
        Assert.False(saved);
        Assert.True(_store.IsSessionOnly);
        Assert.Equal(original, File.ReadAllBytes(_file));

        File.WriteAllText(_file, "{\"trayStyle\":\"rings\"}");
        var repaired = _store.Update(s => s.Workspace.ActiveView = "settings", out saved);
        Assert.True(saved);
        Assert.False(_store.IsSessionOnly);
        Assert.Equal("rings", repaired.TrayStyle);
        Assert.False(repaired.Workspace.FlyoutPinned);
    }

    [Fact]
    public void ExclusiveLockUsesLastGoodSnapshotAndRecoveryDoesNotReplayEdits()
    {
        _store.Save(new AppSettings { Theme = "light", TrayStyle = "digits" });
        byte[] before = File.ReadAllBytes(_file);
        using (File.Open(_file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var temporary = _store.Update(s => s.TrayStyle = "matrix", out bool persisted);
            Assert.False(persisted);
            Assert.True(_store.IsSessionOnly);
            Assert.Equal("light", temporary.Theme);
            temporary.Theme = "dark"; // The caller cannot change the fallback snapshot.
            Assert.Equal("light", _store.Load().Theme);
            Assert.Equal("matrix", _store.Load().TrayStyle);
        }

        Assert.Equal("digits", _store.Load().TrayStyle);
        Assert.False(_store.IsSessionOnly);
        Assert.Equal(before, File.ReadAllBytes(_file));
    }

    [Fact]
    public void ReadableButNotReplaceableKeepsDiskValueAndReportsFailure()
    {
        _store.Save(new AppSettings { TrayStyle = "digits" });
        using (File.Open(_file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var unchanged = _store.Update(s => s.TrayStyle = "matrix", out bool persisted);
            Assert.False(persisted);
            Assert.False(_store.IsSessionOnly);
            Assert.Equal("digits", unchanged.TrayStyle);
            Assert.Equal("digits", _store.Update(s => s.TrayStyle = "rings").TrayStyle);
            Assert.Single(Directory.GetFiles(_directory));
        }

        _store.Update(s => s.TrayStyle = "matrix", out bool saved);
        Assert.True(saved);
        Assert.Equal("matrix", new SettingsStore(_file).Load().TrayStyle);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConcurrentWriterWinsWithoutLeavingTemporaryFiles(bool existed)
    {
        if (existed) _store.Save(new AppSettings());
        const string external = "{\"theme\":\"light\",\"trayStyle\":\"rings\"}";
        var value = _store.Update(s =>
        {
            s.TrayStyle = "matrix";
            File.WriteAllText(_file, external);
        }, out bool saved);
        Assert.False(saved);
        Assert.Equal("rings", value.TrayStyle);
        Assert.Equal(external, File.ReadAllText(_file));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void FailedWriteCannotBecomeASuccessfulEditWhenRecoveryEntersSessionMode()
    {
        _store.Save(new AppSettings { TrayStyle = "digits" });
        var result = _store.UpdateWithResult(value =>
        {
            value.TrayStyle = "matrix";
            File.WriteAllText(_file, "{");
        });
        Assert.Equal(SettingsWriteStatus.Rejected, result.Status);
        Assert.True(_store.IsSessionOnly);
        Assert.Equal("digits", result.Settings.TrayStyle);
        Assert.Equal("{", File.ReadAllText(_file));
    }

    [Fact]
    public void LegacyMigrationAndColumnReorderKeepThirdPartyDataAttachedById()
    {
        File.WriteAllText(_file, @"{
            ""palette"":""gold"", ""theme"":""light"", ""tablePrefsVersion"":1,
            ""vendor"":{""enabled"":true}, ""workspace"":{""vendor"":""workspace""},
            ""tablePrefs"":{""process"":{""vendor"":1,""columns"":[
                {""id"":""cpu"",""vendor"":""cpu-tag""},{""id"":""name"",""vendor"":""name-tag""}
            ]}}
        }", Encoding.UTF8);
        var settings = _store.Load();
        Assert.Equal("telemetry", settings.Palette);
        Assert.Equal(2, settings.TablePrefsVersion);
        Assert.DoesNotContain("vendor", JsonSerializer.Serialize(settings));
        _store.Update(s => s.TablePrefs["process"].Columns.Reverse(), out bool saved);
        Assert.True(saved);

        using var doc = JsonDocument.Parse(File.ReadAllText(_file));
        var root = doc.RootElement;
        Assert.True(root.GetProperty("vendor").GetProperty("enabled").GetBoolean());
        Assert.Equal("workspace", root.GetProperty("workspace").GetProperty("vendor").GetString());
        var table = root.GetProperty("tablePrefs").GetProperty("process");
        Assert.Equal(1, table.GetProperty("vendor").GetInt32());
        Assert.Equal("name-tag", table.GetProperty("columns")[0].GetProperty("vendor").GetString());
        Assert.Equal("cpu-tag", table.GetProperty("columns")[1].GetProperty("vendor").GetString());
    }

    [Fact]
    public void FirstSaveDoesNotReuseOrDeleteAnUnrelatedTmpFile()
    {
        File.WriteAllText(_file + ".tmp", "user-owned");
        _store.Update(s => s.Workspace.ActiveView = "network", out bool saved);
        Assert.True(saved);
        Assert.False(_store.IsSessionOnly);
        Assert.Equal("network", new SettingsStore(_file).Load().Workspace.ActiveView);
        Assert.Equal("user-owned", File.ReadAllText(_file + ".tmp"));
    }
}
