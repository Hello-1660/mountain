using System.Runtime.InteropServices;
using System.Text;

namespace Mountain.Services;

/// <summary>
/// 运行环境探测：MSIX 打包（ApplicationData.LocalFolder）与未打包 exe（%LOCALAPPDATA%\Mountain）共用一套代码。
/// 未打包版（Inno Setup 安装器）没有包身份，不能用 ApplicationData.Current / StartupTask。
/// </summary>
internal static class AppEnvironment
{
    private const int AppModelErrorNoPackage = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, StringBuilder? packageFullName);

    public static bool IsPackaged { get; } = DetectPackaged();

    private static bool DetectPackaged()
    {
        try
        {
            uint length = 0;
            return GetCurrentPackageFullName(ref length, null) != AppModelErrorNoPackage;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 数据目录：MSIX 用 LocalState（Windows.Storage.ApplicationData），未打包用 %LOCALAPPDATA%\Mountain。
    /// </summary>
    public static string LocalDataDirectory
    {
        get
        {
            if (IsPackaged)
            {
                try
                {
                    return Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                }
                catch
                {
                    // 极端情况下退回普通目录
                }
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Mountain");
        }
    }
}
