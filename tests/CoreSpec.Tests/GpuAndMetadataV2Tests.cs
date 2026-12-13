using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class GpuAndMetadataV2Tests
{
    [Fact]
    public void D3dKmtAbi_ConstantsAndStructLayouts_MatchOfficialWdk()
    {
        Assert.Equal(6u, D3dKmtApi.KMTQAITYPE_ADAPTERADDRESS);
        Assert.Equal(15u, D3dKmtApi.KMTQAITYPE_ADAPTERTYPE);
        Assert.Equal(0x1u, D3dKmtApi.ADAPTERTYPE_RENDER_SUPPORTED);
        Assert.Equal(0x4u, D3dKmtApi.ADAPTERTYPE_SOFTWARE_DEVICE);
        Assert.Equal(0x40u, D3dKmtApi.ADAPTERTYPE_INDIRECT_DISPLAY_DEVICE);
        Assert.Equal(0x800u, D3dKmtApi.ADAPTERTYPE_COMPUTE_ONLY);
        Assert.Equal(12, Marshal.SizeOf<D3DKMT_ADAPTERADDRESS>());
        Assert.Equal(24, Marshal.SizeOf<D3DKMT_QUERYADAPTERINFO>());
        Assert.Equal((IntPtr)0, Marshal.OffsetOf<D3DKMT_QUERYADAPTERINFO>(nameof(D3DKMT_QUERYADAPTERINFO.hAdapter)));
        Assert.Equal((IntPtr)4, Marshal.OffsetOf<D3DKMT_QUERYADAPTERINFO>(nameof(D3DKMT_QUERYADAPTERINFO.Type)));
        Assert.Equal((IntPtr)8, Marshal.OffsetOf<D3DKMT_QUERYADAPTERINFO>(nameof(D3DKMT_QUERYADAPTERINFO.pPrivateDriverData)));
        Assert.Equal((IntPtr)16, Marshal.OffsetOf<D3DKMT_QUERYADAPTERINFO>(nameof(D3DKMT_QUERYADAPTERINFO.PrivateDriverDataSize)));
    }

    [Fact]
    public void DxgiAdapterReader_DeduplicatesIddWarpAndPreservesMultiGpuAndComputeOnly()
    {
        Assert.False(DxgiAdapterReader.IsValidPciAddress(0, 0, 0));
        Assert.False(DxgiAdapterReader.IsValidPciAddress(0xFFFFFFFFu, 65535u, 65535u));
        Assert.True(DxgiAdapterReader.IsValidPciAddress(1, 0, 0));

        const uint render = D3dKmtApi.ADAPTERTYPE_RENDER_SUPPORTED | D3dKmtApi.ADAPTERTYPE_HYBRID_DISCRETE;
        const uint idd = D3dKmtApi.ADAPTERTYPE_RENDER_SUPPORTED | D3dKmtApi.ADAPTERTYPE_INDIRECT_DISPLAY_DEVICE;
        var raw = new[]
        {
            new DxgiRawAdapter("0x0_1", "RTX 5090 D", 0x10DE, 0x2B85, 0, 32UL << 30, 64UL << 30, render, 1, 0, 0),
            new DxgiRawAdapter("0x0_2", "RTX 5090 D", 0x10DE, 0x2B85, 0, 32UL << 30, 64UL << 30, render, 1, 0, 0), // alias same PCI
            new DxgiRawAdapter("0x0_3", "Parsec Virtual", 0x10DE, 0x2B85, 0, 0, 64UL << 30, idd, 1, 0, 0),          // IDD excluded
            new DxgiRawAdapter("0x0_4", "Microsoft Basic", 0x1414, 0x008C, DxgiAdapterReader.DXGI_ADAPTER_FLAG_SOFTWARE, 0, 0, D3dKmtApi.ADAPTERTYPE_SOFTWARE_DEVICE, 0, 0, 0),
            new DxgiRawAdapter("0x0_5", "RTX 5090 D", 0x10DE, 0x2B85, 0, 32UL << 30, 64UL << 30, render, 2, 0, 0), // 2nd same-model physical GPU
            new DxgiRawAdapter("0x0_6", "Compute Accelerator", 0x10DE, 0x2330, 0, 80UL << 30, 64UL << 30, D3dKmtApi.ADAPTERTYPE_COMPUTE_ONLY, 3, 0, 0),
            new DxgiRawAdapter("0x0_7", "Unconfirmed PCI A", 0x8086, 0x4680, 0, 128UL << 20, 32UL << 30, D3dKmtApi.ADAPTERTYPE_RENDER_SUPPORTED, 0, 0, 0),
            new DxgiRawAdapter("0x0_8", "Unconfirmed PCI A", 0x8086, 0x4680, 0, 128UL << 20, 32UL << 30, D3dKmtApi.ADAPTERTYPE_RENDER_SUPPORTED, 0, 0, 0)
        };

        var phys = DxgiAdapterReader.DeduplicateAdapters(raw);
        Assert.Equal(5, phys.Count); // PCI 1:0.0 (merged 2 aliases) + PCI 2:0.0 + PCI 3:0.0 compute + 2 unconfirmed PCI kept separate
        Assert.Equal(new[] { "0x0_1", "0x0_2" }, phys[0].AliasLuids);
        Assert.Equal("01:00.0", phys[0].PciLocation);
        Assert.Equal("02:00.0", phys[1].PciLocation);
        Assert.Equal("03:00.0", phys[2].PciLocation);
        Assert.False(phys[3].HasValidPci);
        Assert.False(phys[4].HasValidPci);
        Assert.NotEqual(phys[3].Id, phys[4].Id);
    }

    [Fact]
    public void FileTrustReader_And_ServiceSignatureTarget_EnforceStrictLongZeroAndNoSvchostFallback()
    {
        Assert.Equal(FileSignatureStatus.Valid, FileTrustReader.MapNonZeroStatus(0));
        Assert.NotEqual(FileSignatureStatus.Valid, FileTrustReader.MapNonZeroStatus(1)); // positive non-zero != Valid (never SUCCEEDED)
        Assert.Equal(FileSignatureStatus.Unsigned, FileTrustReader.MapNonZeroStatus(unchecked((int)0x800B0100)));
        Assert.Equal(FileSignatureStatus.Invalid, FileTrustReader.MapNonZeroStatus(unchecked((int)0x800B0111)));

        string tmp = Path.Combine(Path.GetTempPath(), $"corespec-unsigned-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(tmp, new byte[] { 0x4D, 0x5A, 0x00, 0x00 });
        try
        {
            var unsignedInfo = FileTrustReader.VerifyEmbeddedSignature(tmp);
            Assert.NotEqual(FileSignatureStatus.Valid, unsignedInfo.Status);
            Assert.False(unsignedInfo.IsMicrosoftSigned);
        }
        finally { File.Delete(tmp); }

        Assert.Equal("", FileTrustReader.ResolveIndirectString("@nonexistent_corespec_res_12345.dll,-999"));
        Assert.Equal("Plain Description", FileTrustReader.ResolveIndirectString("Plain Description"));

        var noDll = ServiceManager.ResolveServiceSignatureTarget(@"C:\Windows\System32\svchost.exe -k netsvcs", null);
        Assert.Equal("服务 DLL", noDll.TargetLabel);
        Assert.Null(noDll.TargetPath); // Must NEVER fall back to svchost.exe

        var withDll = ServiceManager.ResolveServiceSignatureTarget(@"C:\Windows\System32\svchost.exe -k netsvcs", @"%SystemRoot%\System32\wuaueng.dll");
        Assert.Equal("服务 DLL", withDll.TargetLabel);
        Assert.EndsWith("wuaueng.dll", withDll.TargetPath, StringComparison.OrdinalIgnoreCase);

        var hostExe = ServiceManager.ResolveServiceSignatureTarget(@"""C:\Program Files\Demo\svc.exe"" --run", null);
        Assert.Equal("宿主 EXE", hostExe.TargetLabel);
        Assert.Equal(@"C:\Program Files\Demo\svc.exe", hostExe.TargetPath);
    }

    [Fact]
    public void CpuTopology_NumericClusterEnum_NormalizesInRuleEditorWithoutUndefined()
    {
        var cores = new List<CoreTopologyInfo>();
        for (int i = 0; i < 8; i++)
            cores.Add(new CoreTopologyInfo(i, i, 1, CoreClusterType.Performance, $"P{i}", 5400, (uint)(256 + i), 0, i, 0));
        for (int i = 0; i < 12; i++)
            cores.Add(new CoreTopologyInfo(8 + i, 8 + i, 0, CoreClusterType.Efficiency, $"E{i}", 4200, (uint)(264 + i), 0, 8 + i, 1));
        var topo = new CpuTopology("Mock 8P+12E", 20, 20, true, 8, 12, 3.8, cores);
        string json = JsonSerializer.Serialize(topo, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        using var doc = JsonDocument.Parse(json);
        var arr = doc.RootElement.GetProperty("cores");
        Assert.Equal(JsonValueKind.Number, arr[0].GetProperty("cluster").ValueKind);
        Assert.Equal(1, arr[0].GetProperty("cluster").GetInt32());
        Assert.Equal(2, arr[8].GetProperty("cluster").GetInt32());

        string repoRoot = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repoRoot, "ui", "modules", "core-picker.js")))
            repoRoot = Path.GetDirectoryName(repoRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))!;
        string corePickerPath = Path.Combine(repoRoot, "ui", "modules", "core-picker.js");
        string ruleEditorPath = Path.Combine(repoRoot, "ui", "modules", "rule-editor.js");
        string appJs = File.ReadAllText(Path.Combine(repoRoot, "ui", "app.js"));
        Assert.Contains("CoreSpecCorePicker?.normalizeCores", appJs);
        Assert.Contains("CoreSpecCorePicker?.mountCoreGrid", appJs);
        Assert.Contains("topo.filter(c => c.cluster === 'P')", appJs);
        Assert.Contains("topo.filter(c => c.cluster === 'E')", appJs);
        Assert.DoesNotContain("topo.filter(c => c.cluster === 'P-Core')", appJs);

        // Execute real core-picker.js + rule-editor.js against the real serialized numeric-enum CpuTopology JSON via Node.js
        string nodeScript = @"
const fs = require('fs'), vm = require('vm');
const ctx = { window: {} };
vm.runInNewContext(fs.readFileSync(process.argv[1], 'utf8'), ctx);
vm.runInNewContext(fs.readFileSync(process.argv[2], 'utf8'), ctx);
const cp = ctx.window.CoreSpecCorePicker;
const re = ctx.window.CoreSpecRuleEditor;
const topo = JSON.parse(process.argv[3]);
const norm = cp.normalizeCores(topo);
const normViaRe = re.normalizeCores(topo);
const noLabels = cp.normalizeCores(topo.cores.map(c => ({ ...c, label: '' })));
const aliases = [0, 1, 2, '0', '1', '2', 'P', 'E', 'U', 'P-Core', 'E-Core', 'Performance', 'Efficiency', 'Unified'].map(v => cp.normalizeCluster(v));
console.log(JSON.stringify({
  count: norm.length,
  sameDelegation: JSON.stringify(norm) === JSON.stringify(normViaRe),
  pCount: norm.filter(c => c.cluster === 'P').length,
  eCount: norm.filter(c => c.cluster === 'E').length,
  badLabels: norm.concat(noLabels).filter(c => !c.label || /undefined|nan/i.test(c.label)).length,
  firstP: norm[0].label,
  firstE: norm[8].label,
  fallbackE0: noLabels[8].label,
  aliases
}));";
        var psi = new ProcessStartInfo("node", "") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-e"); psi.ArgumentList.Add(nodeScript); psi.ArgumentList.Add(corePickerPath); psi.ArgumentList.Add(ruleEditorPath); psi.ArgumentList.Add(json);
        using var proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd(), stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(10000);
        Assert.True(proc.ExitCode == 0, $"node exited {proc.ExitCode}: {stderr}");
        using var res = JsonDocument.Parse(stdout);
        Assert.Equal(20, res.RootElement.GetProperty("count").GetInt32());
        Assert.True(res.RootElement.GetProperty("sameDelegation").GetBoolean());
        Assert.Equal(8, res.RootElement.GetProperty("pCount").GetInt32());
        Assert.Equal(12, res.RootElement.GetProperty("eCount").GetInt32());
        Assert.Equal(0, res.RootElement.GetProperty("badLabels").GetInt32());
        Assert.Equal("P0", res.RootElement.GetProperty("firstP").GetString());
        Assert.Equal("E0", res.RootElement.GetProperty("firstE").GetString());
        Assert.Equal("E0", res.RootElement.GetProperty("fallbackE0").GetString());
        Assert.Equal(new[] { "U", "P", "E", "U", "P", "E", "P", "E", "U", "P", "E", "P", "E", "U" },
            res.RootElement.GetProperty("aliases").EnumerateArray().Select(e => e.GetString()).ToArray());
    }
}
