using System.Runtime.InteropServices;
using Mountain.Interop;
using Mountain.Models;

namespace Mountain.Services;

/// <summary>
/// 启动服务：按条目类型分三条路径启动，成功后记录使用。
/// - 商店应用（Packaged）：IApplicationActivationManager + AUMID
/// - 传统程序（Win32）：CreateProcess（带工作目录/参数），失败回退 ShellExecute
/// - 文件夹/网址/命令：ShellExecute
/// </summary>
public sealed class LaunchService
{
    private readonly StoreService _store;

    public LaunchService(StoreService store)
    {
        _store = store;
    }

    /// <summary>启动应用。返回是否成功发起。</summary>
    public bool Launch(AppEntry entry)
    {
        bool ok = entry.Kind switch
        {
            AppEntryKind.Packaged => LaunchPackaged(entry),
            AppEntryKind.Win32 => LaunchWin32(entry),
            AppEntryKind.Folder => ShellExecute(entry.Path!, null),
            AppEntryKind.Url => ShellExecute(entry.Path!, null),
            AppEntryKind.Command => ShellExecute(entry.Path!, entry.Arguments),
            _ => false
        };

        if (ok)
        {
            _store.RecordLaunch(entry.Id);
        }

        return ok;
    }

    private static bool LaunchPackaged(AppEntry entry)
    {
        if (string.IsNullOrEmpty(entry.Aumid))
        {
            return false;
        }

        return AppActivator.Activate(entry.Aumid, entry.Arguments);
    }

    private static bool LaunchWin32(AppEntry entry)
    {
        if (string.IsNullOrEmpty(entry.Path))
        {
            return false;
        }

        // 优先用快捷方式本身启动，保留参数与兼容性设置
        var target = entry.Path;
        var commandLine = target;
        if (!string.IsNullOrEmpty(entry.Arguments))
        {
            commandLine = $"\"{target}\" {entry.Arguments}";
        }
        else
        {
            commandLine = $"\"{target}\"";
        }

        if (TryCreateProcess(commandLine, entry.WorkingDirectory))
        {
            return true;
        }

        // 回退 ShellExecute（等价于双击，可处理 .lnk 与需提权程序）
        return ShellExecute(target, entry.Arguments);
    }

    private static bool TryCreateProcess(string commandLine, string? workingDirectory)
    {
        try
        {
            var si = new NativeMethods.STARTUPINFO
            {
                cb = Marshal.SizeOf<NativeMethods.STARTUPINFO>()
            };
            const uint CREATE_NO_WINDOW = 0x08000000;

            return NativeMethods.CreateProcess(
                null, commandLine, nint.Zero, nint.Zero, false,
                CREATE_NO_WINDOW, nint.Zero, workingDirectory,
                ref si, out var pi);
        }
        catch
        {
            return false;
        }
    }

    private static bool ShellExecute(string file, string? arguments)
    {
        try
        {
            const int SW_SHOWNORMAL = 1;
            var result = NativeMethods.ShellExecute(nint.Zero, "open", file, arguments, null, SW_SHOWNORMAL);
            // 返回值 > 32 表示成功
            return result.ToInt64() > 32;
        }
        catch
        {
            return false;
        }
    }
}
