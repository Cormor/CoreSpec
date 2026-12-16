using System.Runtime.InteropServices;
using System.Text;

namespace CoreSpec.Native;

public readonly record struct NvmlProcessIdentity(uint Pid, long CreateTime)
{
    public bool Matches(uint pid, long createTime) =>
        pid != 0 && createTime > 0 && Pid == pid && CreateTime == createTime;
}

public interface INvmlSource : IDisposable
{
    NvmlProcessIdentity Worker { get; }
    IReadOnlyList<NvmlGpuSnapshot> ReadAll();
}

/// <summary>
/// Read-only NVIDIA Management Library (nvml.dll) loader with PCI (Bus, Device) matching.
/// System32 via LOAD_LIBRARY_SEARCH_SYSTEM32 first; non-reparse NVSMI fallback; conservative on sleeping RTD3 GPUs.
/// </summary>
public sealed unsafe class NvmlReader : INvmlSource
{
    private const uint NVML_CLOCK_GRAPHICS = 0u, NVML_CLOCK_MEM = 2u;
    private const int NVML_ERROR_INSUFFICIENT_POWER = 14, NVML_ERROR_GPU_IS_LOST = 15, NVML_ERROR_OPERATING_SYSTEM = 18, NVML_ERROR_UNKNOWN = 999;

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlPciInfo { public fixed byte BusIdLegacy[16]; public uint Domain, Bus, Device, PciDeviceId, PciSubSystemId; public fixed byte BusId[32]; }

    private IntPtr _module;
    private bool _initialized, _disposed;
    private delegate* unmanaged[Cdecl]<int> _shutdown;
    private delegate* unmanaged[Cdecl]<uint*, int> _getCount;
    private delegate* unmanaged[Cdecl]<uint, IntPtr*, int> _getHandle;
    private delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int> _getName;
    private delegate* unmanaged[Cdecl]<IntPtr, NvmlPciInfo*, int> _getPciInfo;
    private delegate* unmanaged[Cdecl]<IntPtr, uint, uint*, int> _getTemp, _getClock;
    private delegate* unmanaged[Cdecl]<IntPtr, NvmlUtilization*, int> _getUtil;
    private delegate* unmanaged[Cdecl]<IntPtr, NvmlMemory*, int> _getMem;
    private delegate* unmanaged[Cdecl]<IntPtr, uint*, int> _getPower, _getPowerLimit, _getFan, _getPcieGen, _getPcieWidth;
    private delegate* unmanaged[Cdecl]<IntPtr, uint*, uint*, int> _getEncoder, _getDecoder;

    public bool IsAvailable => _initialized && !_disposed;
    public string? DriverVersion { get; private set; }
    public NvmlProcessIdentity Worker => default;

    public static NvmlReader? Open()
    {
        var reader = new NvmlReader();
        if (reader.TryInitialize()) return reader;
        reader.Dispose();
        return null;
    }

    public static string GetFallbackNvmlPath()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return string.IsNullOrWhiteSpace(programFiles) ? "" : Path.Combine(programFiles, "NVIDIA Corporation", "NVSMI", "nvml.dll");
    }

    public static bool IsSafeNonReparsePath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !Path.IsPathRooted(filePath)) return false;
        try
        {
            if (!File.Exists(filePath) || (File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0) return false;
            for (string? dir = Path.GetDirectoryName(filePath); !string.IsNullOrEmpty(dir);)
            {
                if (!Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return false;
                string? parent = Path.GetDirectoryName(dir);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, dir, StringComparison.OrdinalIgnoreCase)) break;
                dir = parent;
            }
            return true;
        }
        catch { return false; }
    }

    public static NvmlGpuSnapshot? MatchByPci(IReadOnlyList<NvmlGpuSnapshot>? snapshots, uint bus, uint device, uint? function = null)
    {
        if (snapshots == null || snapshots.Count == 0) return null;
        NvmlGpuSnapshot? match = null;
        foreach (var s in snapshots)
        {
            if (s.PciBus != bus || s.PciDevice != device) continue;
            if (function.HasValue && s.PciFunction.HasValue && s.PciFunction.Value != function.Value) continue;
            if (match != null) return null;
            match = s;
        }
        return match;
    }

    public bool TryInitialize()
    {
        if (_disposed) return false;
        if (_initialized) return true;
        _module = Kernel32Api.LoadLibraryExW("nvml.dll", IntPtr.Zero, NativeConstants.LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (_module == IntPtr.Zero)
        {
            string fallback = GetFallbackNvmlPath();
            if (IsSafeNonReparsePath(fallback))
                _module = Kernel32Api.LoadLibraryExW(fallback, IntPtr.Zero, NativeConstants.LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | NativeConstants.LOAD_LIBRARY_SEARCH_SYSTEM32);
        }
        if (_module == IntPtr.Zero) return false;
        try
        {
            var init = (delegate* unmanaged[Cdecl]<int>)Proc("nvmlInit_v2", "nvmlInit");
            _shutdown = (delegate* unmanaged[Cdecl]<int>)Proc("nvmlShutdown");
            _getCount = (delegate* unmanaged[Cdecl]<uint*, int>)Proc("nvmlDeviceGetCount_v2", "nvmlDeviceGetCount");
            _getHandle = (delegate* unmanaged[Cdecl]<uint, IntPtr*, int>)Proc("nvmlDeviceGetHandleByIndex_v2", "nvmlDeviceGetHandleByIndex");
            _getName = (delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int>)Proc("nvmlDeviceGetName");
            _getPciInfo = (delegate* unmanaged[Cdecl]<IntPtr, NvmlPciInfo*, int>)Proc("nvmlDeviceGetPciInfo_v3", "nvmlDeviceGetPciInfo_v2", "nvmlDeviceGetPciInfo");
            _getTemp = (delegate* unmanaged[Cdecl]<IntPtr, uint, uint*, int>)Proc("nvmlDeviceGetTemperature");
            _getUtil = (delegate* unmanaged[Cdecl]<IntPtr, NvmlUtilization*, int>)Proc("nvmlDeviceGetUtilizationRates");
            _getMem = (delegate* unmanaged[Cdecl]<IntPtr, NvmlMemory*, int>)Proc("nvmlDeviceGetMemoryInfo");
            _getPower = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Proc("nvmlDeviceGetPowerUsage");
            _getPowerLimit = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Proc("nvmlDeviceGetPowerManagementLimit");
            _getClock = (delegate* unmanaged[Cdecl]<IntPtr, uint, uint*, int>)Proc("nvmlDeviceGetClockInfo");
            _getFan = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Proc("nvmlDeviceGetFanSpeed");
            _getPcieGen = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Proc("nvmlDeviceGetCurrPcieLinkGeneration");
            _getPcieWidth = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Proc("nvmlDeviceGetCurrPcieLinkWidth");
            _getEncoder = (delegate* unmanaged[Cdecl]<IntPtr, uint*, uint*, int>)Proc("nvmlDeviceGetEncoderUtilization");
            _getDecoder = (delegate* unmanaged[Cdecl]<IntPtr, uint*, uint*, int>)Proc("nvmlDeviceGetDecoderUtilization");

            if (init == null || _shutdown == null || _getCount == null || _getHandle == null || init() != 0) { Unload(); return false; }
            var getVer = (delegate* unmanaged[Cdecl]<byte*, uint, int>)Proc("nvmlSystemGetDriverVersion");
            if (getVer != null) { byte* verBuf = stackalloc byte[80]; if (getVer(verBuf, 80) == 0) DriverVersion = ReadUtf8Z(verBuf, 80); }
            _initialized = true;
            return true;
        }
        catch { Unload(); return false; }
    }

    public IReadOnlyList<NvmlGpuSnapshot> ReadAll()
    {
        var list = new List<NvmlGpuSnapshot>();
        if (!_initialized || _disposed || _getCount == null || _getHandle == null) return list;
        uint count = 0;
        if (_getCount(&count) != 0 || count == 0 || count > 16) return list;
        byte* nameBuf = stackalloc byte[96];

        for (uint i = 0; i < count; i++)
        {
            IntPtr dev = IntPtr.Zero;
            if (_getHandle(i, &dev) != 0 || dev == IntPtr.Zero) continue;
            string name = _getName != null && _getName(dev, nameBuf, 96) == 0 ? ReadUtf8Z(nameBuf, 96) ?? $"NVIDIA GPU #{i}" : $"NVIDIA GPU #{i}";

            uint? pciDomain = null, pciBus = null, pciDevice = null, pciFunction = null;
            if (_getPciInfo != null)
            {
                NvmlPciInfo pci = default;
                if (_getPciInfo(dev, &pci) == 0)
                {
                    uint? fn = ParsePciFunction(pci.BusId, 32) ?? ParsePciFunction(pci.BusIdLegacy, 16);
                    if (DxgiAdapterReader.IsValidPciAddress(pci.Bus, pci.Device, fn ?? 0u))
                    {
                        pciDomain = pci.Domain; pciBus = pci.Bus; pciDevice = pci.Device; pciFunction = fn;
                    }
                }
            }

            double? tempC = null, gpuUtil = null, memCtrlUtil = null, powerW = null, powerLimitW = null;
            ulong? vramUsed = null, vramTotal = null;
            uint? coreClk = null, memClk = null, fanPct = null, pcieGen = null, pcieWidth = null, encUtil = null, decUtil = null;
            bool asleep = false;

            if (_getTemp != null)
            {
                uint t = 0;
                int rc = _getTemp(dev, 0, &t);
                if (rc == 0 && t <= 150) tempC = t;
                else if (IsSleeping(rc)) asleep = true;
            }
            if (!asleep && _getUtil != null)
            {
                NvmlUtilization u = default;
                int rc = _getUtil(dev, &u);
                if (rc == 0) { gpuUtil = u.Gpu; memCtrlUtil = u.Memory; }
                else if (IsSleeping(rc)) asleep = true;
            }
            if (!asleep)
            {
                if (_getMem != null) { NvmlMemory m = default; if (_getMem(dev, &m) == 0) { vramTotal = m.Total; vramUsed = m.Used; } }
                if (ReadU32(_getPower, dev) is uint mw) powerW = Math.Round(mw / 1000.0, 1);
                if (ReadU32(_getPowerLimit, dev) is uint lm and > 0) powerLimitW = Math.Round(lm / 1000.0, 1);
                if (ReadU32Arg(_getClock, dev, NVML_CLOCK_GRAPHICS) is uint gc and > 0 and <= 10000) coreClk = gc;
                if (ReadU32Arg(_getClock, dev, NVML_CLOCK_MEM) is uint mc and > 0 and <= 50000) memClk = mc;
                if (ReadU32(_getFan, dev) is uint fan and <= 100) fanPct = fan;
                if (ReadU32(_getPcieGen, dev) is uint pg and >= 1 and <= 8) pcieGen = pg;
                if (ReadU32(_getPcieWidth, dev) is uint pw and >= 1 and <= 32) pcieWidth = pw;
                if (ReadUtil2(_getEncoder, dev) is uint enc and <= 100) encUtil = enc;
                if (ReadUtil2(_getDecoder, dev) is uint dec and <= 100) decUtil = dec;
            }

            list.Add(new NvmlGpuSnapshot(i, name, gpuUtil, memCtrlUtil, vramUsed, vramTotal, tempC, powerW,
                pciDomain, pciBus, pciDevice, pciFunction, powerLimitW, coreClk, memClk, fanPct, pcieGen, pcieWidth, encUtil, decUtil, DriverVersion));
        }
        return list;
    }

    private static bool IsSleeping(int rc) => rc is NVML_ERROR_INSUFFICIENT_POWER or NVML_ERROR_GPU_IS_LOST or NVML_ERROR_OPERATING_SYSTEM or NVML_ERROR_UNKNOWN;
    private static uint? ReadU32(delegate* unmanaged[Cdecl]<IntPtr, uint*, int> fn, IntPtr dev) { uint v = 0; return fn != null && fn(dev, &v) == 0 ? v : null; }
    private static uint? ReadU32Arg(delegate* unmanaged[Cdecl]<IntPtr, uint, uint*, int> fn, IntPtr dev, uint arg) { uint v = 0; return fn != null && fn(dev, arg, &v) == 0 ? v : null; }
    private static uint? ReadUtil2(delegate* unmanaged[Cdecl]<IntPtr, uint*, uint*, int> fn, IntPtr dev) { uint v = 0, sp = 0; return fn != null && fn(dev, &v, &sp) == 0 ? v : null; }

    private static string? ReadUtf8Z(byte* buf, int maxLen)
    {
        int len = 0;
        while (len < maxLen && buf[len] != 0) len++;
        string s = Encoding.UTF8.GetString(buf, len).Trim();
        return s.Length > 0 ? s : null;
    }

    private static uint? ParsePciFunction(byte* busId, int maxLen)
    {
        string? text = ReadUtf8Z(busId, maxLen);
        int dot = text != null ? text.LastIndexOf('.') : -1;
        return dot >= 0 && dot + 1 < text!.Length && uint.TryParse(text.AsSpan(dot + 1), out uint fn) && fn <= 7u ? fn : null;
    }

    private IntPtr Proc(params string[] names)
    {
        foreach (string n in names) { IntPtr p = Kernel32Api.GetProcAddress(_module, n); if (p != IntPtr.Zero) return p; }
        return IntPtr.Zero;
    }

    private void Unload()
    {
        if (_initialized) { try { if (_shutdown != null) _shutdown(); } catch { } _initialized = false; }
        _shutdown = null; _getCount = null; _getHandle = null; _getName = null; _getPciInfo = null;
        _getTemp = null; _getUtil = null; _getMem = null; _getPower = null; _getPowerLimit = null;
        _getClock = null; _getFan = null; _getPcieGen = null; _getPcieWidth = null; _getEncoder = null; _getDecoder = null;
        DriverVersion = null;
        if (_module != IntPtr.Zero) { Kernel32Api.FreeLibrary(_module); _module = IntPtr.Zero; }
    }

    public void Dispose() { if (_disposed) return; _disposed = true; Unload(); }
}

public sealed record NvmlGpuSnapshot(
    uint Index, string Name, double? GpuUtilPct, double? MemCtrlUtilPct,
    ulong? VramUsedBytes, ulong? VramTotalBytes, double? TemperatureC, double? PowerWatts,
    uint? PciDomain = null, uint? PciBus = null, uint? PciDevice = null, uint? PciFunction = null,
    double? PowerLimitWatts = null, uint? CoreClockMhz = null, uint? MemClockMhz = null, uint? FanPct = null,
    uint? PcieGen = null, uint? PcieWidth = null, uint? EncoderUtilPct = null, uint? DecoderUtilPct = null,
    string? DriverVersion = null);
