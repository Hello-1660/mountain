using System.Runtime.InteropServices;

namespace Mountain.Interop;

/// <summary>
/// IApplicationActivationManager：通过 AUMID 启动打包应用（UWP/MSIX）。
/// 不能用 CreateProcess 直接跑 UWP 的 exe。
/// </summary>

[ComImport]
[Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IApplicationActivationManager
{
    void ActivateApplication(
        [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
        [MarshalAs(UnmanagedType.LPWStr)] string? arguments,
        uint options,
        out uint processId);

    void ActivateForFile(
        [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
        nint itemArray,
        [MarshalAs(UnmanagedType.LPWStr)] string verb,
        out uint processId);

    void ActivateForProtocol(
        [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
        nint itemArray,
        out uint processId);
}

public static class AppActivator
{
    private static readonly Guid CLSID_ApplicationActivationManager =
        new("45BA127D-10A8-46EA-8AB7-56EA9078943C");

    public static bool Activate(string aumid, string? arguments = null)
    {
        try
        {
            var type = Type.GetTypeFromCLSID(CLSID_ApplicationActivationManager);
            if (type is null)
            {
                return false;
            }

            var obj = Activator.CreateInstance(type);
            if (obj is not IApplicationActivationManager manager)
            {
                return false;
            }

            const int AO_NOERRORUI = 0x00000002;
            manager.ActivateApplication(aumid, arguments, AO_NOERRORUI, out _);
            Marshal.ReleaseComObject(obj);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
