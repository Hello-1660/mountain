using System.Diagnostics;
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

    /// <summary>
    /// 在文件资源管理器中打开应用位置并选中目标（启动台右键菜单）：
    /// - 传统程序优先选中真实目标 exe（AppEntry.Id 对 Win32 即规范化后的目标路径），
    ///   exe 已不存在时退回 .lnk / 脚本等入口文件；文件夹本身则定位到该文件夹。
    /// - 商店应用在“应用程序”虚拟文件夹（shell:AppsFolder）中定位到对应 AUMID，
    ///   定位失败时退回它若有的 .lnk 快捷方式。
    /// - 网址没有文件位置，返回 false。
    /// </summary>
    public bool OpenInFileExplorer(AppEntry entry)
    {
        try
        {
            if (entry.Kind == AppEntryKind.Packaged)
            {
                return OpenPackagedInFileExplorer(entry);
            }

            if (entry.Kind == AppEntryKind.Url)
            {
                return false;
            }

            // 先找存在的真实目标（exe），再退回入口文件（.lnk / 脚本 / 文件夹）
            foreach (var candidate in new[] { entry.Id, entry.Path })
            {
                var path = NormalizePath(candidate);
                if (path is not null && File.Exists(path) && RevealInFileExplorer(path))
                {
                    return true;
                }
            }

            foreach (var candidate in new[] { entry.Id, entry.Path })
            {
                var path = NormalizePath(candidate);
                if (path is not null && Directory.Exists(path) && RevealInFileExplorer(path))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool OpenPackagedInFileExplorer(AppEntry entry)
    {
        var aumid = !string.IsNullOrWhiteSpace(entry.Aumid)
            ? entry.Aumid
            : CatalogIdentity.IsAumid(entry.Id) ? entry.Id : null;

        // 商店应用没有可执行的本地路径：在资源管理器的“应用程序”虚拟文件夹中选中它。
        if (!string.IsNullOrWhiteSpace(aumid) &&
            RevealInFileExplorer($"shell:AppsFolder\\{aumid}"))
        {
            return true;
        }

        // 退回：若有快捷方式（AUMID .lnk），定位到快捷方式文件
        var shortcut = NormalizePath(entry.Path);
        if (shortcut is not null && File.Exists(shortcut) && RevealInFileExplorer(shortcut))
        {
            return true;
        }

        // 最后退回打开“应用程序”文件夹
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder")
            {
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? NormalizePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            var path = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>调用 Shell API 打开资源管理器并选中给定 shell 项（文件、文件夹或 shell: 命名空间项）。</summary>
    private static bool RevealInFileExplorer(string shellName)
    {
        try
        {
            var hr = NativeMethods.SHParseDisplayName(shellName, nint.Zero, out var pidl, 0, out _);
            if (hr != 0 || pidl == nint.Zero)
            {
                return false;
            }

            try
            {
                return NativeMethods.SHOpenFolderAndSelectItems(pidl, 0, nint.Zero, 0) == 0;
            }
            finally
            {
                NativeMethods.ILFree(pidl);
            }
        }
        catch
        {
            return false;
        }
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
