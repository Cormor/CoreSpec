using System.Runtime.InteropServices;

namespace CoreSpec.Native;

public enum D3DKMT_SCHEDULINGPRIORITYCLASS : int
{
    Idle = 0,
    BelowNormal = 1,
    Normal = 2,
    AboveNormal = 3,
    High = 4,
    Realtime = 5
}

/// <summary>Official WDK d3dkmthk.h user-mode thunks (gdi32.dll); all return raw NTSTATUS.</summary>
public static class D3dKmtApi
{
    public const uint KMTQAITYPE_ADAPTERADDRESS = 6u;
    public const uint KMTQAITYPE_ADAPTERTYPE = 15u;
    public const uint ADAPTERTYPE_RENDER_SUPPORTED = 0x00000001u;
    public const uint ADAPTERTYPE_DISPLAY_SUPPORTED = 0x00000002u;
    public const uint ADAPTERTYPE_SOFTWARE_DEVICE = 0x00000004u;
    public const uint ADAPTERTYPE_HYBRID_DISCRETE = 0x00000010u;
    public const uint ADAPTERTYPE_HYBRID_INTEGRATED = 0x00000020u;
    public const uint ADAPTERTYPE_INDIRECT_DISPLAY_DEVICE = 0x00000040u;
    public const uint ADAPTERTYPE_COMPUTE_ONLY = 0x00000800u;

    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern int D3DKMTOpenAdapterFromLuid(ref D3DKMT_OPENADAPTERFROMLUID openAdapter);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO queryInfo);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER closeAdapter);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern int D3DKMTGetProcessSchedulingPriorityClass(IntPtr hProcess, out D3DKMT_SCHEDULINGPRIORITYCLASS priority);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    public static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr hProcess, D3DKMT_SCHEDULINGPRIORITYCLASS priority);
}
