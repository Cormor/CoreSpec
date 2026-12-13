using System.Runtime.InteropServices;

namespace CoreSpec.Native;

public sealed record DxgiRawAdapter(
    string Luid, string Name, uint VendorId, uint DeviceId, uint DxgiFlags,
    ulong DedicatedVideoMemoryBytes, ulong SharedSystemMemoryBytes,
    uint? AdapterTypeFlags, uint? PciBus, uint? PciDevice, uint? PciFunction);

public sealed record DxgiPhysicalAdapter(
    string Id, string Luid, IReadOnlyList<string> AliasLuids, string Name, uint VendorId, uint DeviceId,
    bool HasValidPci, uint? PciBus, uint? PciDevice, uint? PciFunction, string? PciLocation,
    bool IsIntegrated, ulong DedicatedVideoMemoryBytes, ulong SharedSystemMemoryBytes, uint AdapterTypeFlags);

/// <summary>Zero-VRAM DXGI + D3DKMT physical GPU enumerator; filters WARP and IDD virtual nodes.</summary>
public static class DxgiAdapterReader
{
    public const uint DXGI_ADAPTER_FLAG_SOFTWARE = 0x2u;
    private const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
    private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct DXGI_ADAPTER_DESC1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public LUID AdapterLuid;
        public uint Flags;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr ppFactory);

    public static string FormatLuid(LUID luid) => $"0x{(uint)luid.HighPart:x8}_{luid.LowPart:x8}";

    public static bool IsValidPciAddress(uint bus, uint device, uint function) =>
        bus <= 255u && device <= 31u && function <= 7u && (bus != 0u || device != 0u || function != 0u);

    public static bool ShouldExcludeAdapter(uint dxgiFlags, uint? adapterTypeFlags)
    {
        if ((dxgiFlags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0) return true;
        if (!adapterTypeFlags.HasValue) return false;
        uint f = adapterTypeFlags.Value;
        return (f & (D3dKmtApi.ADAPTERTYPE_SOFTWARE_DEVICE | D3dKmtApi.ADAPTERTYPE_INDIRECT_DISPLAY_DEVICE)) != 0 ||
               (f & (D3dKmtApi.ADAPTERTYPE_RENDER_SUPPORTED | D3dKmtApi.ADAPTERTYPE_COMPUTE_ONLY)) == 0;
    }

    public static unsafe IReadOnlyList<DxgiPhysicalAdapter> EnumeratePhysicalAdapters()
    {
        var raw = new List<DxgiRawAdapter>(8);
        IntPtr factory = IntPtr.Zero;
        try
        {
            if (CreateDXGIFactory1(in IID_IDXGIFactory1, out factory) < 0 || factory == IntPtr.Zero)
                return Array.Empty<DxgiPhysicalAdapter>();
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)factory)[12];
            for (uint i = 0; i < 64; i++)
            {
                IntPtr adapter = IntPtr.Zero;
                int hr = enumAdapters1(factory, i, &adapter);
                if (hr == DXGI_ERROR_NOT_FOUND || hr < 0 || adapter == IntPtr.Zero) break;
                try
                {
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, DXGI_ADAPTER_DESC1*, int>)(*(IntPtr**)adapter)[10];
                    DXGI_ADAPTER_DESC1 desc = default;
                    if (getDesc1(adapter, &desc) < 0) continue;
                    int len = 0;
                    while (len < 128 && desc.Description[len] != '\0') len++;
                    string name = new string(desc.Description, 0, len).Trim();
                    if (name.Length == 0) name = $"GPU {desc.VendorId:X4}:{desc.DeviceId:X4}";
                    QueryKmtInfo(desc.AdapterLuid, out uint? typeFlags, out D3DKMT_ADAPTERADDRESS? pci);
                    raw.Add(new DxgiRawAdapter(
                        FormatLuid(desc.AdapterLuid), name, desc.VendorId, desc.DeviceId, desc.Flags,
                        (ulong)desc.DedicatedVideoMemory, (ulong)desc.SharedSystemMemory,
                        typeFlags, pci?.BusNumber, pci?.DeviceNumber, pci?.FunctionNumber));
                }
                finally { ReleaseCom(adapter); }
            }
        }
        catch { return Array.Empty<DxgiPhysicalAdapter>(); }
        finally { ReleaseCom(factory); }
        return DeduplicateAdapters(raw);
    }

    public static IReadOnlyList<DxgiPhysicalAdapter> DeduplicateAdapters(IEnumerable<DxgiRawAdapter> rawAdapters)
    {
        var result = new List<DxgiPhysicalAdapter>(4);
        var byPci = new Dictionary<string, (int Index, List<string> Aliases)>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in rawAdapters)
        {
            if (ShouldExcludeAdapter(raw.DxgiFlags, raw.AdapterTypeFlags)) continue;
            bool hasPci = raw.PciBus.HasValue && raw.PciDevice.HasValue && raw.PciFunction.HasValue &&
                          IsValidPciAddress(raw.PciBus.Value, raw.PciDevice.Value, raw.PciFunction.Value);
            uint typeFlags = raw.AdapterTypeFlags ?? 0u;
            bool isIntegrated = (typeFlags & D3dKmtApi.ADAPTERTYPE_HYBRID_INTEGRATED) != 0 ||
                                ((typeFlags & D3dKmtApi.ADAPTERTYPE_HYBRID_DISCRETE) == 0 && raw.DedicatedVideoMemoryBytes <= 512UL * 1024 * 1024);
            string id = hasPci
                ? $"pci:{raw.VendorId:x4}:{raw.DeviceId:x4}:{raw.PciBus!.Value}:{raw.PciDevice!.Value}:{raw.PciFunction!.Value}"
                : $"luid:{raw.Luid}";
            if (hasPci && byPci.TryGetValue(id, out var existing))
            {
                if (!existing.Aliases.Contains(raw.Luid, StringComparer.OrdinalIgnoreCase)) existing.Aliases.Add(raw.Luid);
                if (raw.DedicatedVideoMemoryBytes > result[existing.Index].DedicatedVideoMemoryBytes)
                    result[existing.Index] = result[existing.Index] with
                    {
                        Name = raw.Name, DedicatedVideoMemoryBytes = raw.DedicatedVideoMemoryBytes, SharedSystemMemoryBytes = raw.SharedSystemMemoryBytes
                    };
                continue;
            }
            var aliases = new List<string> { raw.Luid };
            if (hasPci) byPci[id] = (result.Count, aliases);
            string? pciLoc = hasPci ? $"{raw.PciBus!.Value:X2}:{raw.PciDevice!.Value:X2}.{raw.PciFunction!.Value}" : null;
            result.Add(new DxgiPhysicalAdapter(
                id, raw.Luid, aliases, raw.Name, raw.VendorId, raw.DeviceId, hasPci,
                hasPci ? raw.PciBus : null, hasPci ? raw.PciDevice : null, hasPci ? raw.PciFunction : null, pciLoc,
                isIntegrated, raw.DedicatedVideoMemoryBytes, raw.SharedSystemMemoryBytes, typeFlags));
        }
        return result;
    }

    private static unsafe void QueryKmtInfo(LUID luid, out uint? adapterTypeFlags, out D3DKMT_ADAPTERADDRESS? pciAddress)
    {
        adapterTypeFlags = null;
        pciAddress = null;
        var open = new D3DKMT_OPENADAPTERFROMLUID { AdapterLuid = luid };
        if (D3dKmtApi.D3DKMTOpenAdapterFromLuid(ref open) != NativeConstants.STATUS_SUCCESS || open.hAdapter == 0) return;
        try
        {
            D3DKMT_ADAPTERTYPE typeInfo = default;
            var qt = new D3DKMT_QUERYADAPTERINFO { hAdapter = open.hAdapter, Type = D3dKmtApi.KMTQAITYPE_ADAPTERTYPE, pPrivateDriverData = (IntPtr)(&typeInfo), PrivateDriverDataSize = (uint)sizeof(D3DKMT_ADAPTERTYPE) };
            if (D3dKmtApi.D3DKMTQueryAdapterInfo(ref qt) == NativeConstants.STATUS_SUCCESS) adapterTypeFlags = typeInfo.Value;
            D3DKMT_ADAPTERADDRESS addr = default;
            var qa = new D3DKMT_QUERYADAPTERINFO { hAdapter = open.hAdapter, Type = D3dKmtApi.KMTQAITYPE_ADAPTERADDRESS, pPrivateDriverData = (IntPtr)(&addr), PrivateDriverDataSize = (uint)sizeof(D3DKMT_ADAPTERADDRESS) };
            if (D3dKmtApi.D3DKMTQueryAdapterInfo(ref qa) == NativeConstants.STATUS_SUCCESS && IsValidPciAddress(addr.BusNumber, addr.DeviceNumber, addr.FunctionNumber))
                pciAddress = addr;
        }
        finally
        {
            var close = new D3DKMT_CLOSEADAPTER { hAdapter = open.hAdapter };
            D3dKmtApi.D3DKMTCloseAdapter(ref close);
        }
    }

    private static unsafe void ReleaseCom(IntPtr obj)
    {
        if (obj != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)obj)[2])(obj);
    }
}
