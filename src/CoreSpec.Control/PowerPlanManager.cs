using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using CoreSpec.Native;

namespace CoreSpec.Control;

public sealed record PowerPlanInfo(string Guid, string Name, bool IsActive);

public interface IPowerPlanAdapter
{
    IReadOnlyList<PowerPlanInfo> ListPowerPlans();
    Guid? GetActivePowerPlanGuid();
    bool SetActivePowerPlan(Guid schemeGuid, out uint win32Error);
}

public sealed class PowerPlanManager : IPowerPlanAdapter
{
    private const uint ErrorNoMoreItems = 259;
    private const uint ErrorInvalidData = 13;
    private const uint ErrorNotFound = 1168;
    private const uint ErrorInvalidState = 5023;
    private static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly Guid High = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    public IReadOnlyList<PowerPlanInfo> ListPowerPlans()
    {
        var schemes = EnumerateSchemes();
        var active = GetActivePowerPlanGuid();
        return schemes.Select(id => new PowerPlanInfo(id.ToString("D"), ReadName(id), id == active)).ToArray();
    }

    private static unsafe List<Guid> EnumerateSchemes()
    {
        var schemes = new List<Guid>();
        for (uint index = 0; ; index++)
        {
            Guid id = default;
            uint size = (uint)sizeof(Guid);
            uint status = PowrprofApi.PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                NativeConstants.ACCESS_SCHEME, index, (IntPtr)(&id), ref size);
            if (status == ErrorNoMoreItems) return schemes;
            if (status != 0) throw new Win32Exception((int)status);
            if (size != sizeof(Guid) || id == Guid.Empty) throw new Win32Exception((int)ErrorInvalidData);
            schemes.Add(id);
        }
    }

    private static unsafe string ReadName(Guid id)
    {
        // PowerReadFriendlyName reports bytes, not UTF-16 code units. A rename may race the size query.
        uint size = 0;
        uint status = PowrprofApi.PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero,
            IntPtr.Zero, IntPtr.Zero, ref size);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (status != 0 && status != NativeConstants.ERROR_MORE_DATA) break;
            if (size is 0 or > 65536 || (size & 1) != 0) break;
            var bytes = new byte[size];
            fixed (byte* buffer = bytes)
                status = PowrprofApi.PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero,
                    IntPtr.Zero, (IntPtr)buffer, ref size);
            if (status == NativeConstants.ERROR_MORE_DATA) continue;
            if (status != 0 || size > bytes.Length || (size & 1) != 0) break;
            string name = Encoding.Unicode.GetString(bytes, 0, (int)size).TrimEnd('\0');
            if (!string.IsNullOrWhiteSpace(name)) return name;
            break;
        }
        return id.ToString("D");
    }

    public Guid? GetActivePowerPlanGuid() => ReadActive(out _);

    private static Guid? ReadActive(out uint error)
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            error = PowrprofApi.PowerGetActiveScheme(IntPtr.Zero, out buffer);
            if (error != 0) return null;
            if (buffer != IntPtr.Zero)
            {
                var id = Marshal.PtrToStructure<Guid>(buffer);
                if (id != Guid.Empty) return id;
            }
            error = ErrorInvalidData;
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero) Kernel32Api.LocalFree(buffer);
        }
    }

    public bool SetActivePowerPlan(Guid schemeGuid) => SetActivePowerPlan(schemeGuid, out _);

    public bool SetActivePowerPlan(Guid schemeGuid, out uint win32Error)
    {
        win32Error = NativeConstants.ERROR_INVALID_PARAMETER;
        if (schemeGuid == Guid.Empty) return false;
        try
        {
            if (!EnumerateSchemes().Contains(schemeGuid))
            {
                win32Error = ErrorNotFound;
                return false;
            }
        }
        catch (Win32Exception ex)
        {
            win32Error = (uint)ex.NativeErrorCode;
            return false;
        }

        win32Error = PowrprofApi.PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
        if (win32Error != 0) return false;
        if (ReadActive(out win32Error) == schemeGuid) return true;
        if (win32Error == 0) win32Error = ErrorInvalidState;
        return false;
    }

    public static Guid? FindBestPerformancePlanGuid(IReadOnlyList<PowerPlanInfo> plans)
    {
        // Prefer built-in identities over localized or user-renamed copies.
        Guid? high = null, namedUltimate = null, namedHigh = null;
        foreach (var plan in plans)
        {
            if (!Guid.TryParse(plan.Guid, out var id) || id == Guid.Empty) continue;
            if (id == Ultimate) return id;
            if (id == High) high = id;
            if (plan.Name.Contains("卓越性能") || plan.Name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase))
                namedUltimate ??= id;
            if (plan.Name.Contains("高性能") || plan.Name.Contains("High performance", StringComparison.OrdinalIgnoreCase))
                namedHigh ??= id;
        }
        return high ?? namedUltimate ?? namedHigh;
    }
}
