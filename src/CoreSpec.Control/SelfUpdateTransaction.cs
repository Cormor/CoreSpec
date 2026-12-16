using System.Diagnostics;
using System.Text.Json;

namespace CoreSpec.Control;

public static partial class SelfUpdateApplier
{
    private sealed record ReceiptChange(string Path, string BeforeHash, byte[] Bytes);

    private static ReceiptChange? ReadReceiptChange(
        string target, string? installRoot, string oldVersion, string oldHash, string newVersion, string newHash)
    {
        installRoot ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                     "Programs", "CoreSpec");
        if (!target.Equals(Path.Combine(installRoot, "CoreSpec.exe"), StringComparison.OrdinalIgnoreCase) &&
            !target.Equals(Path.Combine(installRoot, "app", "CoreSpec.exe"), StringComparison.OrdinalIgnoreCase))
            return null;

        string path = Path.Combine(Path.GetDirectoryName(target)!, "version.json");
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            return null;
        EnsureNoReparsePointInChain(path);
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > 65536)
            return null;

        try
        {
            using var doc = JsonDocument.Parse(file);
            JsonElement root = doc.RootElement;
            string? Field(string name) =>
                root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() : null;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any(p => !names.Add(p.Name)) ||
                Field("name") != "CoreSpec" || Field("executable") != "CoreSpec.exe" ||
                Field("version") != oldVersion ||
                !string.Equals(Field("executableSha256"), oldHash, StringComparison.OrdinalIgnoreCase))
                return null;

            using var output = new MemoryStream();
            using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                foreach (var property in root.EnumerateObject())
                {
                    switch (property.Name)
                    {
                        case "version": writer.WriteString(property.Name, newVersion); break;
                        case "executableSha256": writer.WriteString(property.Name, newHash); break;
                        case "installedAt": writer.WriteString(property.Name, DateTimeOffset.UtcNow); break;
                        case "source":
                            writer.WriteString(property.Name,
                                $"https://github.com/{ReleaseUpdateService.DefaultRepo}/releases/download/v{newVersion}/CoreSpec-v{newVersion}-win-x64.exe");
                            break;
                        default: property.WriteTo(writer); break;
                    }
                }
                writer.WriteEndObject();
            }

            file.Position = 0;
            return new ReceiptChange(path, ReleaseUpdateService.ComputeStreamSha256(file), output.ToArray());
        }
        catch (JsonException)
        {
            // A sidecar with an unknown format does not belong to us.
            return null;
        }
    }

    // Same cooperative lock as scripts/build.ps1. Never truncate or remove somebody else's lock.
    internal static FileStream OpenDestinationLease(string directory) =>
        new(Path.Combine(directory, ".corespec-build.lock"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);

    private static int ReplaceAndRelaunch(FileStream source, string target, string oldHash, string expectedHash,
                                          ReceiptChange? receipt, Action<string, string>? relaunch)
    {
        var exe = new Replacement(target, oldHash, expectedHash);
        var record = receipt == null ? null :
            new Replacement(receipt.Path, receipt.BeforeHash, ReleaseUpdateService.Sha256Hex(receipt.Bytes));
        int failure = 37;
        bool committed = false;
        try
        {
            using var lease = OpenDestinationLease(Path.GetDirectoryName(target)!);
            try
            {
                if (!exe.Stage(stream => source.CopyTo(stream)))
                    return 36;
                if (record != null && !record.Stage(stream => stream.Write(receipt!.Bytes)))
                    return 37;
                exe.Apply();
                record?.Apply();
                using var image = ReleaseUpdateService.OpenVerifiedImage(target, expectedHash);
                if (relaunch != null)
                {
                    failure = 43;
                    relaunch(target, source.Name);
                }
                committed = true;
            }
            catch (Exception ex) when (!committed)
            {
                // Always try both, in reverse order. Do not overwrite later external changes.
                bool receiptRestored = record?.Restore() ?? true;
                bool exeRestored = exe.Restore();
                if (!receiptRestored || !exeRestored)
                    return 42;
                return ex is InvalidDataException ? 40 : failure;
            }
            finally
            {
                record?.Cleanup(committed);
                exe.Cleanup(committed);
            }
            return 0;
        }
        catch
        {
            // Once the process was created, disposal failures do not revoke the handoff.
            return committed ? 0 : 37;
        }
    }

    internal static ProcessStartInfo CreateRelaunchInfo(string target, string staged)
    {
        var info = new ProcessStartInfo(target)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(target)!
        };
        info.ArgumentList.Add("--no-uac");
        info.ArgumentList.Add($"--cleanup-update-stage={staged}");
        return info;
    }

    private static void LaunchUpdatedApp(string target, string staged)
    {
        var process = Process.Start(CreateRelaunchInfo(target, staged)) ?? throw new InvalidOperationException("无法启动核鉴");
        try { process.Dispose(); } catch { }
    }

    private sealed class Replacement
    {
        private readonly string _path;
        private readonly string _before;
        private readonly string _after;
        private readonly string _temp;
        private readonly string _backup;
        private bool _created;
        private bool _attempted;
        private bool _applied;

        public Replacement(string path, string before, string after)
        {
            _path = path;
            _before = before;
            _after = after;
            string prefix = Path.Combine(Path.GetDirectoryName(path)!, $".corespec-{Guid.NewGuid():N}");
            _temp = prefix + ".new";
            _backup = prefix + ".bak";
        }

        public bool Stage(Action<FileStream> write)
        {
            using var stream = new FileStream(_temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            _created = true;
            write(stream);
            stream.Flush(flushToDisk: true);
            stream.Position = 0;
            return ReleaseUpdateService.ComputeStreamSha256(stream) == _after;
        }

        public void Apply()
        {
            for (int attempt = 0; ; attempt++)
            {
                Verify(_temp, _after);
                Verify(_path, _before);
                _attempted = true;
                try
                {
                    File.Replace(_temp, _path, _backup);
                    _applied = true;
                    _created = false;
                    break;
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) &&
                    attempt < 6 && File.Exists(_temp) && !File.Exists(_backup))
                {
                    Thread.Sleep(120);
                }
            }
            // Check what was actually displaced, not only the pre-swap snapshot.
            Verify(_backup, _before);
            Verify(_path, _after);
        }

        public bool Restore()
        {
            if (!_attempted) return true;
            try
            {
                if (!File.Exists(_backup))
                {
                    if (_applied) return false;
                    Verify(_path, _before);
                    return true;
                }

                Verify(_backup, _before);
                EnsureNoReparsePointInChain(_path);
                if (File.Exists(_path))
                {
                    Verify(_path, _after);
                    File.Replace(_backup, _path, null);
                }
                else
                {
                    File.Move(_backup, _path);
                }
                Verify(_path, _before);
                return true;
            }
            catch { return false; }
        }

        public void Cleanup(bool committed)
        {
            if (_created) DeleteOwnedFile(_temp, null);
            if (committed) DeleteOwnedFile(_backup, _before);
        }

        private static void DeleteOwnedFile(string path, string? hash)
        {
            try
            {
                EnsureNoReparsePointInChain(path);
                if (hash != null) Verify(path, hash);
                File.Delete(path);
            }
            catch { }
        }

        private static void Verify(string path, string hash)
        {
            using var verified = ReleaseUpdateService.OpenVerifiedImage(path, hash);
        }
    }
}
