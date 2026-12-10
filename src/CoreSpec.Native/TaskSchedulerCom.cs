using System.Runtime.InteropServices;

namespace CoreSpec.Native;

public static class TaskSchedulerConstants
{
    public static readonly Guid ClsidTaskScheduler = new("0F87369F-A4E5-4CFC-BD3E-73E6154572DD");

    public const int TASK_CREATE_OR_UPDATE = 0x06;
    public const int TASK_DONT_ADD_PRINCIPAL_ACE = 0x10;
    public const int TASK_LOGON_INTERACTIVE_TOKEN = 3;

    public const int DACL_SECURITY_INFORMATION = 0x00000004;
    public const int ALL_SD_INFO = 0x00000007;

    public static ITaskService CreateTaskService()
    {
        Type? comType = Type.GetTypeFromCLSID(ClsidTaskScheduler, throwOnError: true);
        object? instance = Activator.CreateInstance(comType!);
        if (instance is not ITaskService service)
            throw new InvalidComObjectException("Failed to create Windows Task Scheduler 2.0 COM service.");
        return service;
    }
}

/// <summary>
/// Zero-dependency Windows Task Scheduler 2.0 COM interfaces (IDispatch-bound with exact verified DispIds
/// from taskschd.dll TypeLib to prevent vtable slot drift).
/// </summary>
[ComImport]
[Guid("2FABA4C7-4DA9-4013-9697-20CC3FD40F85")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface ITaskService
{
    [DispId(1)]
    [return: MarshalAs(UnmanagedType.Interface)]
    ITaskFolder GetFolder([In, MarshalAs(UnmanagedType.BStr)] string path);

    [DispId(4)]
    void Connect(
        [In, Optional, MarshalAs(UnmanagedType.Struct)] object? serverName,
        [In, Optional, MarshalAs(UnmanagedType.Struct)] object? user,
        [In, Optional, MarshalAs(UnmanagedType.Struct)] object? domain,
        [In, Optional, MarshalAs(UnmanagedType.Struct)] object? password);

    [DispId(5)]
    bool Connected
    {
        [return: MarshalAs(UnmanagedType.VariantBool)]
        get;
    }
}

[ComImport]
[Guid("8CFAC062-A080-4C15-9A88-AA7C2AF80DFC")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface ITaskFolder
{
    [DispId(1)]
    string Name
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        get;
    }

    [DispId(0)]
    string Path
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        get;
    }

    [DispId(3)]
    [return: MarshalAs(UnmanagedType.Interface)]
    ITaskFolder GetFolder([In, MarshalAs(UnmanagedType.BStr)] string path);

    [DispId(5)]
    [return: MarshalAs(UnmanagedType.Interface)]
    ITaskFolder CreateFolder(
        [In, MarshalAs(UnmanagedType.BStr)] string subFolderName,
        [In, Optional, MarshalAs(UnmanagedType.Struct)] object? sddl);

    [DispId(6)]
    void DeleteFolder(
        [In, MarshalAs(UnmanagedType.BStr)] string subFolderName,
        [In] int flags);

    [DispId(7)]
    [return: MarshalAs(UnmanagedType.Interface)]
    IRegisteredTask GetTask([In, MarshalAs(UnmanagedType.BStr)] string path);

    [DispId(9)]
    void DeleteTask(
        [In, MarshalAs(UnmanagedType.BStr)] string name,
        [In] int flags);

    [DispId(10)]
    [return: MarshalAs(UnmanagedType.Interface)]
    IRegisteredTask RegisterTask(
        [In, MarshalAs(UnmanagedType.BStr)] string path,
        [In, MarshalAs(UnmanagedType.BStr)] string xmlText,
        [In] int flags,
        [In, MarshalAs(UnmanagedType.Struct)] object? userId,
        [In, MarshalAs(UnmanagedType.Struct)] object? password,
        [In] int logonType,
        [In, Optional, MarshalAs(UnmanagedType.Struct)] object? sddl);

    [DispId(12)]
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetSecurityDescriptor([In] int securityInformation);

    [DispId(13)]
    void SetSecurityDescriptor(
        [In, MarshalAs(UnmanagedType.BStr)] string sddl,
        [In] int flags);
}

[ComImport]
[Guid("9C86F320-DEE3-4DD1-B972-A303F26B061E")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface IRegisteredTask
{
    [DispId(1)]
    string Name
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        get;
    }

    [DispId(0)]
    string Path
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        get;
    }

    [DispId(2)]
    int State { get; }

    [DispId(3)]
    bool Enabled
    {
        [return: MarshalAs(UnmanagedType.VariantBool)]
        get;
        [param: MarshalAs(UnmanagedType.VariantBool)]
        set;
    }

    [DispId(5)]
    [return: MarshalAs(UnmanagedType.Interface)]
    object? Run([In, MarshalAs(UnmanagedType.Struct)] object? @params);

    [DispId(14)]
    string Xml
    {
        [return: MarshalAs(UnmanagedType.BStr)]
        get;
    }

    [DispId(15)]
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetSecurityDescriptor([In] int securityInformation);
}
