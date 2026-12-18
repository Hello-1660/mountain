using System.Runtime.InteropServices;
using System.Text;
using Mountain.Data;
using Mountain.Models;

namespace Mountain.Services;

/// <summary>
/// 目录条目身份/时间戳的规范化工具。
///
/// 身份规则：
/// - 商店应用（有 AUMID）：<c>aumid:&lt;小写 AUMID&gt;</c>；
/// - 传统程序：<c>exe:&lt;规范化目标 exe 小写全路径&gt;</c>。
///   目标路径先展开环境变量/去引号 → 绝对路径 → GetFinalPathNameByHandle（解析符号链接/8.3 短名）
///   → GetLongPathName 兜底 → 小写不变文化。这样同一 exe 经由不同快捷方式、大小写、8.3 名或
///   符号链接出现时只保留一行。
/// - 实在没有目标（既无 AUMID 也无路径）时才退回 名称+发布者，避免把无关条目合并。
/// </summary>
public static class CatalogIdentity
{
    private const uint FILE_READ_ATTRIBUTES = 0x00000080;
    private const uint FILE_SHARE_READ_WRITE_DELETE = 0x00000007;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string lpszShortPath, StringBuilder lpszLongPath, uint cchBuffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        IntPtr hFile,
        StringBuilder lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    #region AUMID / 路径判定

    /// <summary>是否形如 <c>PackageFamilyName!AppId</c> 的 AppUserModelID。</summary>
    public static bool IsAumid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var v = value.Trim();
        if (v.Length < 3 || v.IndexOf('!') <= 0)
        {
            return false;
        }

        if (v.Contains('\\') || v.Contains('/'))
        {
            return false;
        }

        // 盘符路径（C:...）不是 AUMID；AUMID 里不会出现冒号。
        if (v.Contains(':'))
        {
            return false;
        }

        return true;
    }

    /// <summary>看起来像文件系统路径（而非 AUMID/任意标记）。</summary>
    public static bool IsPathLike(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var v = value.Trim();
        if (IsAumid(v))
        {
            return false;
        }

        return v.Contains('\\') || v.Contains('/') || v.Contains(':') || v.Contains('.');
    }

    /// <summary>提取条目对应的 AUMID（兼容旧目录缺 Aumid 字段但 Id/Kind 表明是商店应用的情况）。</summary>
    public static string? TryGetAumid(ScannedAppDto? app)
    {
        if (app is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(app.Aumid))
        {
            return app.Aumid.Trim();
        }

        if (!string.IsNullOrWhiteSpace(app.Id))
        {
            if (IsAumid(app.Id))
            {
                return app.Id.Trim();
            }
        }

        return null;
    }

    /// <summary>提取条目对应的 Win32 目标路径（兼容旧目录没有 TargetPath 字段的情况）。</summary>
    public static string? TryGetTargetPath(ScannedAppDto? app)
    {
        if (app is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(app.TargetPath) && !IsAumid(app.TargetPath))
        {
            return app.TargetPath.Trim();
        }

        if (!string.IsNullOrWhiteSpace(app.Id) && !IsAumid(app.Id) && IsPathLike(app.Id))
        {
            return app.Id.Trim();
        }

        if (!string.IsNullOrWhiteSpace(app.IconKey))
        {
            try
            {
                var spec = IconSourceSpec.Parse(app.IconKey);
                if (!string.IsNullOrEmpty(spec.Path) && !IsAumid(spec.Path))
                {
                    return spec.Path;
                }
            }
            catch
            {
                // 忽略坏 IconKey，继续尝试其它字段
            }
        }

        if (!string.IsNullOrWhiteSpace(app.Path) &&
            app.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return app.Path.Trim();
        }

        return null;
    }

    #endregion

    #region 规范化

    /// <summary>
    /// 解析真实目标路径（保留真实大小写；去引号/展开环境变量/绝对化/解析符号链接与 8.3 名）。
    /// 输入是 AUMID 或空时返回 null；文件不存在时仍返回绝对路径（不清洗 8.3 名）。
    /// </summary>
    public static string? ResolveTargetPath(string? rawTarget)
    {
        var raw = UnquoteTarget(rawTarget);
        if (raw.Length == 0 || IsAumid(raw))
        {
            return null;
        }

        var expanded = Environment.ExpandEnvironmentVariables(raw).Trim().Trim('"').Trim();
        if (expanded.Length == 0 || IsAumid(expanded))
        {
            return null;
        }

        string full;
        try
        {
            full = Path.GetFullPath(expanded);
        }
        catch
        {
            return expanded;
        }

        var exists = FileExistsSafe(full) || DirectoryExistsSafe(full);
        if (!exists)
        {
            return full;
        }

        // GetFinalPathNameByHandle 同时解析符号链接/联接点、8.3 短名与真实大小写。
        var final = TryGetFinalPath(full);
        if (!string.IsNullOrEmpty(final))
        {
            return final;
        }

        var longPath = TryGetLongPath(full);
        return string.IsNullOrEmpty(longPath) ? full : longPath;
    }

    /// <summary>规范化目标身份键（小写不变文化）；无法解析时返回 null。</summary>
    public static string? CanonicalTargetKey(string? rawTarget)
    {
        var resolved = ResolveTargetPath(rawTarget);
        return string.IsNullOrEmpty(resolved) ? null : resolved.ToLowerInvariant();
    }

    /// <summary>
    /// 路径引用用于字典查找的规范化形式：展开环境变量、绝对化、去引号；保留大小写（Key 不区分大小写）。
    /// 不做磁盘访问（不解析符号链接/短名），供旧路径引用查表；真实目标解析交给 ResolveTargetPath。
    /// </summary>
    public static string? NormalizeLookupPath(string? rawPath)
    {
        var raw = UnquoteTarget(rawPath);
        if (raw.Length == 0 || IsAumid(raw))
        {
            return null;
        }

        var expanded = Environment.ExpandEnvironmentVariables(raw).Trim().Trim('"').Trim();
        if (expanded.Length == 0 || IsAumid(expanded))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(expanded);
        }
        catch
        {
            return expanded;
        }
    }

    /// <summary>
    /// 把旧引用（exe id / .lnk 路径 / AUMID）整理成稳定的黑名单形式：
    /// 能解析到磁盘的路径解析符号链接/短名后小写，AUMID 保留原样，非路径标记仅去空白并小写。
    /// </summary>
    public static string CanonicalizeReference(string? reference)
    {
        var raw = reference?.Trim() ?? string.Empty;
        if (raw.Length == 0)
        {
            return string.Empty;
        }

        if (IsAumid(raw))
        {
            return raw;
        }

        if (!IsPathLike(raw))
        {
            return raw.ToLowerInvariant();
        }

        var resolved = ResolveTargetPath(raw);
        return string.IsNullOrEmpty(resolved) ? raw.ToLowerInvariant() : resolved.ToLowerInvariant();
    }

    /// <summary>两个引用是否指向同一目标（路径按规范化目标比较；不解析 .lnk 内容）。</summary>
    public static bool SameTargetIdentity(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
        {
            return false;
        }

        var ra = a.Trim();
        var rb = b.Trim();
        if (IsAumid(ra) || IsAumid(rb))
        {
            return string.Equals(ra, rb, StringComparison.OrdinalIgnoreCase);
        }

        if (!IsPathLike(ra) || !IsPathLike(rb))
        {
            return string.Equals(ra, rb, StringComparison.OrdinalIgnoreCase);
        }

        var ka = CanonicalTargetKey(ra);
        var kb = CanonicalTargetKey(rb);
        return !string.IsNullOrEmpty(ka) && string.Equals(ka, kb, StringComparison.OrdinalIgnoreCase);
    }

    private static string UnquoteTarget(string? rawTarget)
    {
        var raw = rawTarget?.Trim() ?? string.Empty;
        if (raw.Length == 0)
        {
            return string.Empty;
        }

        // 形如 "\"C:\path with space\app.exe\" --args"：取第一个引号段。
        if (raw[0] == '"')
        {
            var end = raw.IndexOf('"', 1);
            if (end > 1)
            {
                return raw[1..end].Trim();
            }
        }

        return raw.Trim('"').Trim();
    }

    private static string? TryGetFinalPath(string fullPath)
    {
        IntPtr handle = IntPtr.Zero;
        try
        {
            var pathToOpen = fullPath;
            if (pathToOpen.Length >= 260 && !pathToOpen.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                pathToOpen = @"\\?\" + pathToOpen;
            }

            handle = CreateFileW(
                pathToOpen,
                FILE_READ_ATTRIBUTES,
                FILE_SHARE_READ_WRITE_DELETE,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS,
                IntPtr.Zero);

            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            {
                return null;
            }

            var buffer = new StringBuilder(1024);
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0)
            {
                return null;
            }

            if (length >= buffer.Capacity)
            {
                buffer = new StringBuilder((int)length + 2);
                length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
                if (length == 0)
                {
                    return null;
                }
            }

            var result = buffer.ToString();
            if (result.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                result = @"\\" + result[8..];
            }
            else if (result.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                result = result[4..];
            }

            return result.Length > 0 ? result : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (handle != IntPtr.Zero && handle != new IntPtr(-1))
            {
                try { CloseHandle(handle); } catch { /* 忽略 */ }
            }
        }
    }

    private static string? TryGetLongPath(string fullPath)
    {
        try
        {
            var buffer = new StringBuilder(1024);
            var length = GetLongPathNameW(fullPath, buffer, (uint)buffer.Capacity);
            if (length == 0)
            {
                return null;
            }

            if (length >= buffer.Capacity)
            {
                buffer = new StringBuilder((int)length + 2);
                length = GetLongPathNameW(fullPath, buffer, (uint)buffer.Capacity);
                if (length == 0)
                {
                    return null;
                }
            }

            return buffer.ToString();
        }
        catch
        {
            return null;
        }
    }

    #endregion

    #region 去重键 / 图标 / 时间戳

    /// <summary>
    /// 去重键：AUMID → 规范化目标 exe → 名称+发布者兜底。
    /// 注意不能按 IconKey 去重：新 IconKey 是 "iconPath,index" 令牌，自定义 .ico 的条目会被误拆成多行。
    /// </summary>
    public static string DedupeKey(ScannedAppDto app)
    {
        var aumid = TryGetAumid(app);
        if (!string.IsNullOrEmpty(aumid))
        {
            return "aumid:" + aumid.ToLowerInvariant();
        }

        var target = TryGetTargetPath(app);
        if (!string.IsNullOrEmpty(target))
        {
            var key = CanonicalTargetKey(target);
            if (!string.IsNullOrEmpty(key))
            {
                return "exe:" + key;
            }

            return "exe:" + target.Trim().ToLowerInvariant();
        }

        var name = (app.Name ?? string.Empty).Trim().ToLowerInvariant();
        var publisher = (app.Publisher ?? string.Empty).Trim().ToLowerInvariant();
        if (name.Length == 0 && publisher.Length == 0)
        {
            return "fallback-id:" + (app.Id ?? string.Empty).Trim().ToLowerInvariant();
        }

        return "fallback:" + name + "|" + publisher;
    }

    /// <summary>
    /// 构造图标令牌（IconSourceSpec: "path,index"）及有效图标文件的修改时间戳。
    /// 自定义图标路径不存在时回退到目标 exe + index 0。
    /// </summary>
    public static (string IconKey, long IconStamp) BuildIconToken(string? targetPath, string? iconLocation)
    {
        var target = targetPath?.Trim() ?? string.Empty;
        if (target.Length == 0 || IsAumid(target))
        {
            return (string.Empty, 0);
        }

        IconSourceSpec spec;
        try
        {
            spec = IconSourceSpec.FromShortcut(target, iconLocation);
        }
        catch
        {
            spec = new IconSourceSpec(target, 0);
        }

        if (string.IsNullOrEmpty(spec.Path))
        {
            spec = new IconSourceSpec(target, 0);
        }
        else if (!string.Equals(spec.Path, target, StringComparison.OrdinalIgnoreCase) &&
                 !FileExistsSafe(spec.Path))
        {
            // 快捷方式指向的自定义 .ico/dll 已不存在：回退到 target 自身图标。
            spec = new IconSourceSpec(target, 0);
        }

        return (spec.ToToken(), GetFileStamp(spec.Path));
    }

    /// <summary>文件最后修改时间戳（UTC Ticks）；不存在/空路径返回 0。</summary>
    public static long GetFileStamp(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return 0;
        }

        try
        {
            var p = path.Trim().Trim('"');
            if (p.Length == 0 || !File.Exists(p))
            {
                return 0;
            }

            return File.GetLastWriteTimeUtc(p).Ticks;
        }
        catch
        {
            return 0;
        }
    }

    public static bool FileExistsSafe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            return File.Exists(path.Trim().Trim('"'));
        }
        catch
        {
            return false;
        }
    }

    private static bool DirectoryExistsSafe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            return Directory.Exists(path.Trim().Trim('"'));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>已移除项没有候选可匹配时使用的友好名：文件名（不是整条路径）。</summary>
    public static string FriendlyNameFromId(string? id)
    {
        var raw = id?.Trim() ?? string.Empty;
        if (raw.Length == 0)
        {
            return "未知应用";
        }

        if (IsAumid(raw))
        {
            return raw;
        }

        try
        {
            var name = Path.GetFileName(raw);
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }
        catch
        {
            // 忽略非法路径字符
        }

        return raw;
    }

    /// <summary>复制 DTO，避免墓碑/持久化对象与候选对象共享可变引用。</summary>
    public static ScannedAppDto Clone(ScannedAppDto source)
    {
        return new ScannedAppDto
        {
            Id = source.Id,
            Name = source.Name,
            Path = source.Path,
            Aumid = source.Aumid,
            Kind = source.Kind,
            Arguments = source.Arguments,
            WorkingDirectory = source.WorkingDirectory,
            IconKey = source.IconKey,
            TargetPath = source.TargetPath,
            TargetStamp = source.TargetStamp,
            ShortcutStamp = source.ShortcutStamp,
            IconStamp = source.IconStamp,
            Publisher = source.Publisher,
            Source = source.Source,
            Manual = source.Manual,
            Valid = source.Valid
        };
    }

    #endregion
}
