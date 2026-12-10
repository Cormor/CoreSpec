using System.Runtime.InteropServices;

namespace CoreSpec.Native;

/// <summary>
/// Read-only NVIDIA Management Library (nvml.dll) loader.
/// Loads from System32 via LOAD_LIBRARY_SEARCH_SYSTEM32 first; falls back strictly to
/// ProgramFiles\NVIDIA Corporation\NVSMI\nvml.dll after verifying no reparse points on any path segment.
/// Never writes GPU state or allocates VRAM.
/// </summary>
public sealed class NvmlReader : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlInitV2Delegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlShutdownDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetCountV2Delegate(out uint deviceCount);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetHandleByIndexV2Delegate(uint index, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetNameDelegate(IntPtr device, [Out] byte[] name, uint length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetTemperatureDelegate(IntPtr device, uint sensorType, out uint temp);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetUtilizationRatesDelegate(IntPtr device, out NvmlUtilization utilization);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetMemoryInfoDelegate(IntPtr device, out NvmlMemory memory);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetPowerUsageDelegate(IntPtr device, out uint powerMw);

    private IntPtr _module;
    private bool _initialized;
    private bool _disposed;
    private NvmlShutdownDelegate? _shutdown;
    private NvmlDeviceGetCountV2Delegate? _getCount;
    private NvmlDeviceGetHandleByIndexV2Delegate? _getHandle;
    private NvmlDeviceGetNameDelegate? _getName;
    private NvmlDeviceGetTemperatureDelegate? _getTemp;
    private NvmlDeviceGetUtilizationRatesDelegate? _getUtil;
    private NvmlDeviceGetMemoryInfoDelegate? _getMem;
    private NvmlDeviceGetPowerUsageDelegate? _getPower;

    public bool IsAvailable => _initialized && !_disposed;

    public static string GetFallbackNvmlPath()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return string.IsNullOrWhiteSpace(programFiles)
            ? ""
            : Path.Combine(programFiles, "NVIDIA Corporation", "NVSMI", "nvml.dll");
    }

    public static bool IsSafeNonReparsePath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !Path.IsPathRooted(filePath))
            return false;

        try
        {
            if (!File.Exists(filePath))
                return false;

            FileAttributes fileAttrs = File.GetAttributes(filePath);
            if ((fileAttrs & FileAttributes.ReparsePoint) != 0)
                return false;

            string? dir = Path.GetDirectoryName(filePath);
            while (!string.IsNullOrEmpty(dir))
            {
                if (!Directory.Exists(dir))
                    return false;

                FileAttributes dirAttrs = File.GetAttributes(dir);
                if ((dirAttrs & FileAttributes.ReparsePoint) != 0)
                    return false;

                string? parent = Path.GetDirectoryName(dir);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, dir, StringComparison.OrdinalIgnoreCase))
                    break;
                dir = parent;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryInitialize()
    {
        if (_disposed) return false;
        if (_initialized) return true;

        _module = Kernel32Api.LoadLibraryExW("nvml.dll", IntPtr.Zero, NativeConstants.LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (_module == IntPtr.Zero)
        {
            string fallbackPath = GetFallbackNvmlPath();
            if (IsSafeNonReparsePath(fallbackPath))
            {
                _module = Kernel32Api.LoadLibraryExW(
                    fallbackPath,
                    IntPtr.Zero,
                    NativeConstants.LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | NativeConstants.LOAD_LIBRARY_SEARCH_SYSTEM32);
            }
        }
        if (_module == IntPtr.Zero) return false;

        try
        {
            var init = GetFunc<NvmlInitV2Delegate>("nvmlInit_v2") ?? GetFunc<NvmlInitV2Delegate>("nvmlInit");
            _shutdown = GetFunc<NvmlShutdownDelegate>("nvmlShutdown");
            _getCount = GetFunc<NvmlDeviceGetCountV2Delegate>("nvmlDeviceGetCount_v2") ?? GetFunc<NvmlDeviceGetCountV2Delegate>("nvmlDeviceGetCount");
            _getHandle = GetFunc<NvmlDeviceGetHandleByIndexV2Delegate>("nvmlDeviceGetHandleByIndex_v2") ?? GetFunc<NvmlDeviceGetHandleByIndexV2Delegate>("nvmlDeviceGetHandleByIndex");
            _getName = GetFunc<NvmlDeviceGetNameDelegate>("nvmlDeviceGetName");
            _getTemp = GetFunc<NvmlDeviceGetTemperatureDelegate>("nvmlDeviceGetTemperature");
            _getUtil = GetFunc<NvmlDeviceGetUtilizationRatesDelegate>("nvmlDeviceGetUtilizationRates");
            _getMem = GetFunc<NvmlDeviceGetMemoryInfoDelegate>("nvmlDeviceGetMemoryInfo");
            _getPower = GetFunc<NvmlDeviceGetPowerUsageDelegate>("nvmlDeviceGetPowerUsage");

            if (init == null || _shutdown == null || _getCount == null || _getHandle == null)
            {
                Unload();
                return false;
            }

            if (init() != 0)
            {
                Unload();
                return false;
            }

            _initialized = true;
            return true;
        }
        catch
        {
            Unload();
            return false;
        }
    }

    public IReadOnlyList<NvmlGpuSnapshot> ReadAll()
    {
        var list = new List<NvmlGpuSnapshot>();
        if (!_initialized || _disposed || _getCount == null || _getHandle == null) return list;

        if (_getCount(out uint count) != 0 || count == 0 || count > 16) return list;
        byte[] nameBuf = new byte[96];

        for (uint i = 0; i < count; i++)
        {
            if (_getHandle(i, out IntPtr dev) != 0 || dev == IntPtr.Zero) continue;

            string name = $"NVIDIA GPU #{i}";
            if (_getName != null && _getName(dev, nameBuf, (uint)nameBuf.Length) == 0)
            {
                int nul = Array.IndexOf(nameBuf, (byte)0);
                name = System.Text.Encoding.UTF8.GetString(nameBuf, 0, nul >= 0 ? nul : nameBuf.Length).Trim();
            }

            double? tempC = null;
            if (_getTemp != null && _getTemp(dev, 0, out uint t) == 0 && t <= 150) tempC = t;

            double? gpuUtil = null;
            double? memCtrlUtil = null;
            if (_getUtil != null && _getUtil(dev, out var u) == 0)
            {
                gpuUtil = u.Gpu;
                memCtrlUtil = u.Memory;
            }

            ulong? vramTotal = null;
            ulong? vramUsed = null;
            if (_getMem != null && _getMem(dev, out var m) == 0)
            {
                vramTotal = m.Total;
                vramUsed = m.Used;
            }

            double? powerW = null;
            if (_getPower != null && _getPower(dev, out uint mw) == 0)
            {
                powerW = Math.Round(mw / 1000.0, 1);
            }

            list.Add(new NvmlGpuSnapshot(i, name, gpuUtil, memCtrlUtil, vramUsed, vramTotal, tempC, powerW));
        }

        return list;
    }

    private T? GetFunc<T>(string name) where T : Delegate
    {
        IntPtr ptr = Kernel32Api.GetProcAddress(_module, name);
        return ptr == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    private void Unload()
    {
        if (_initialized)
        {
            try { _shutdown?.Invoke(); } catch { }
            _initialized = false;
        }
        if (_module != IntPtr.Zero)
        {
            Kernel32Api.FreeLibrary(_module);
            _module = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unload();
    }
}

public sealed record NvmlGpuSnapshot(
    uint Index,
    string Name,
    double? GpuUtilPct,
    double? MemCtrlUtilPct,
    ulong? VramUsedBytes,
    ulong? VramTotalBytes,
    double? TemperatureC,
    double? PowerWatts);
