using System.Runtime.InteropServices;

namespace Mountain.Interop;

/// <summary>
/// .lnk 解析结果。
/// </summary>
public sealed class ShortcutInfo
{
    public string? TargetPath { get; set; }
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? IconLocation { get; set; }
    public int ShowCommand { get; set; }
}

/// <summary>
/// 解析 .lnk：WScript.Shell 读 TargetPath/Arguments/WorkingDirectory/IconLocation（很快，且
/// IconLocation 只有它读得到；Shell.Application 的 System.Link.IconLocation 为 null），
/// 目标为空/非绝对路径时（AUMID 快捷方式如 ChatGPT.lnk、Shell 特殊链接）回退 Shell.Application
/// 的 System.Link.TargetParsingPath，保留对 AUMID 目标的解析能力。
///
/// 实测 211 个链接：WScript ~0.2s；Shell.Application 仅对少数非普通链接调用。
/// COM 根对象按线程缓存复用，避免每个链接都 CoCreateInstance。
/// </summary>
public static class ShellLinkFactory
{
    [ThreadStatic] private static object? t_wscript;
    [ThreadStatic] private static object? t_shell;
    [ThreadStatic] private static object? t_shellFolder;
    [ThreadStatic] private static string? t_shellFolderPath;

    /// <summary>解析 .lnk；解析失败返回 null。</summary>
    public static ShortcutInfo? Resolve(string lnkPath)
    {
        if (string.IsNullOrWhiteSpace(lnkPath))
        {
            return null;
        }

        ShortcutInfo? fromWscript = null;
        try
        {
            fromWscript = ResolveViaWScript(lnkPath);
        }
        catch
        {
            ResetWScript();
        }

        // WScript 已给出绝对目标路径：普通 Win32 快捷方式，无需再走较慢的 Shell.Application。
        if (fromWscript is not null && LooksLikeAbsolutePath(fromWscript.TargetPath))
        {
            return fromWscript;
        }

        ShortcutInfo? fromShell = null;
        try
        {
            fromShell = ResolveViaShell(lnkPath);
        }
        catch
        {
            ResetShell();
        }

        if (fromWscript is null)
        {
            return fromShell;
        }

        if (fromShell is null)
        {
            return fromWscript;
        }

        return new ShortcutInfo
        {
            // Shell 的 TargetParsingPath 能解析 AUMID；WScript 的字段更完整（参数/工作目录/图标位置）。
            TargetPath = FirstNonEmpty(fromShell.TargetPath, fromWscript.TargetPath),
            Arguments = FirstNonEmpty(fromShell.Arguments, fromWscript.Arguments),
            WorkingDirectory = FirstNonEmpty(fromWscript.WorkingDirectory, fromShell.WorkingDirectory),
            IconLocation = FirstNonEmpty(fromWscript.IconLocation, fromShell.IconLocation),
            ShowCommand = 0
        };
    }

    #region WScript.Shell（主路径）

    private static ShortcutInfo? ResolveViaWScript(string lnkPath)
    {
        dynamic wscript = GetWScript();
        object? com = null;
        try
        {
            // 不存在的 .lnk 不会抛异常，而是返回空目标的内存快捷方式；损坏的 lnk 可能抛异常。
            com = wscript.CreateShortcut(lnkPath);
            if (com is null)
            {
                return null;
            }

            dynamic shortcut = com;
            var info = new ShortcutInfo
            {
                TargetPath = NullIfEmpty(AsString(shortcut.TargetPath)),
                Arguments = NullIfEmpty(AsString(shortcut.Arguments)),
                WorkingDirectory = NullIfEmpty(ExpandEnv(AsString(shortcut.WorkingDirectory))),
                IconLocation = NullIfEmpty(AsString(shortcut.IconLocation)),
                ShowCommand = 0
            };
            return info;
        }
        finally
        {
            ReleaseComObject(com);
        }
    }

    private static object GetWScript()
    {
        if (t_wscript is null)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell")
                       ?? throw new InvalidOperationException("WScript.Shell ProgID unavailable");
            t_wscript = Activator.CreateInstance(type)
                        ?? throw new InvalidOperationException("WScript.Shell cannot be created");
        }

        return t_wscript;
    }

    private static void ResetWScript() => t_wscript = null;

    #endregion

    #region Shell.Application（AUMID / 特殊链接回退）

    private static ShortcutInfo? ResolveViaShell(string lnkPath)
    {
        var dir = System.IO.Path.GetDirectoryName(lnkPath);
        var name = System.IO.Path.GetFileName(lnkPath);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name))
        {
            return null;
        }

        dynamic shell = GetShell();
        object? folderCom = GetShellFolder(shell, dir);
        if (folderCom is null)
        {
            return null;
        }

        object? itemCom = null;
        try
        {
            dynamic folder = folderCom;
            itemCom = folder.ParseName(name);
            if (itemCom is null)
            {
                return null;
            }

            dynamic item = itemCom;
            return new ShortcutInfo
            {
                TargetPath = AsString(item.ExtendedProperty("System.Link.TargetParsingPath"))
                             ?? AsString(item.Path),
                Arguments = NullIfEmpty(AsString(item.ExtendedProperty("System.Link.Arguments"))),
                WorkingDirectory = NullIfEmpty(AsString(item.ExtendedProperty("System.Link.WorkingDirectory"))),
                IconLocation = NullIfEmpty(AsString(item.ExtendedProperty("System.Link.IconLocation"))),
                ShowCommand = 0
            };
        }
        finally
        {
            ReleaseComObject(itemCom);
        }
    }

    private static object GetShell()
    {
        if (t_shell is null)
        {
            var type = Type.GetTypeFromProgID("Shell.Application")
                       ?? throw new InvalidOperationException("Shell.Application ProgID unavailable");
            t_shell = Activator.CreateInstance(type)
                      ?? throw new InvalidOperationException("Shell.Application cannot be created");
            t_shellFolder = null;
            t_shellFolderPath = null;
        }

        return t_shell;
    }

    private static object? GetShellFolder(dynamic shell, string dir)
    {
        if (t_shellFolder is not null
            && string.Equals(t_shellFolderPath, dir, StringComparison.OrdinalIgnoreCase))
        {
            return t_shellFolder;
        }

        t_shellFolder = null;
        t_shellFolderPath = null;

        object? folder = shell.NameSpace(dir);
        if (folder is null)
        {
            return null;
        }

        t_shellFolder = folder;
        t_shellFolderPath = dir;
        return t_shellFolder;
    }

    private static void ResetShell()
    {
        t_shell = null;
        t_shellFolder = null;
        t_shellFolderPath = null;
    }

    #endregion

    #region 辅助

    private static string? AsString(object? value) => value as string;

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? FirstNonEmpty(string? preferred, string? fallback) =>
        string.IsNullOrWhiteSpace(preferred) ? fallback : preferred;

    private static string? ExpandEnv(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.IndexOf('%') < 0)
        {
            return value;
        }

        try
        {
            return Environment.ExpandEnvironmentVariables(value);
        }
        catch
        {
            return value;
        }
    }

    /// <summary>WScript 目标为空（AUMID 快捷方式/特殊链接）或不是绝对路径时，才需要 Shell.Application 兜底。</summary>
    private static bool LooksLikeAbsolutePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            var path = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
            return path.Length > 0 && System.IO.Path.IsPathFullyQualified(path);
        }
        catch
        {
            return false;
        }
    }

    private static void ReleaseComObject(object? com)
    {
        if (com is null)
        {
            return;
        }

        try
        {
            if (Marshal.IsComObject(com))
            {
                Marshal.FinalReleaseComObject(com);
            }
        }
        catch
        {
            // 释放失败交给 RCW 终结器
        }
    }

    #endregion
}
