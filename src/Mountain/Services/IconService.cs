using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Mountain.Interop;

namespace Mountain.Services;

/// <summary>
/// 图标提取与缓存。用 Win32 SHDefExtractIconW（按图标文件 + 索引）取 HICON，失败回退
/// SHGetFileInfo，再转 PNG——不走 WinRT 文件 API，避免 MSIX 访问 C:\Program Files 时的权限拦截。
///
/// 图标来源统一为 <see cref="IconSourceSpec"/> 的 <c>path,index</c> 令牌（旧数据纯路径按 index=0）。
/// 缓存键 v3 = 来源路径 + 索引 + 有效图标文件 mtime（+ .lnk 时叠加 lnk mtime / 目标 exe mtime /
/// IconLocation 图标文件 mtime / 尺寸 / 文件长度）；exe/ico 原地更新或快捷方式换图标都会生成新键，
/// GetCachedPath 与 EnsureIcon 共用同一套 BuildRequest 计算，保证 UI 查到的缓存与生成结果一致。
/// </summary>
public sealed class IconService
{
    private const string CacheVersion = "v3";

    /// <summary>缓存键各字段分隔符（不会出现在 Windows 路径中）。</summary>
    private const char KeySeparator = '\u001F';

    private readonly string _iconsDir;

    public IconService(string iconsDir)
    {
        _iconsDir = iconsDir;
        Directory.CreateDirectory(_iconsDir);
    }

    /// <summary>
    /// 取应用图标，返回缓存 PNG 路径；失败返回 null（UI 用字形回退）。
    /// </summary>
    public Task<string?> EnsureIconAsync(string? filePath, int size = 48) =>
        Task.Run(() => EnsureIcon(filePath, size));

    /// <summary>
    /// 计算某个来源对应的缓存路径（供 UI 直接查已生成的缓存，避免重复生成/串图）。
    /// 与 <see cref="EnsureIconAsync"/> 使用同一套键，因此只要缓存已生成就必然命中。
    /// </summary>
    public string? GetCachedPath(string? sourcePath, int size = 48)
    {
        var request = BuildRequest(sourcePath, size);
        if (request is null)
        {
            return null;
        }

        var cached = Path.Combine(_iconsDir, request.Key + ".png");
        return File.Exists(cached) ? cached : null;
    }

    private string? EnsureIcon(string? filePath, int size)
    {
        var request = BuildRequest(filePath, size);
        if (request is null)
        {
            return null;
        }

        var cached = Path.Combine(_iconsDir, request.Key + ".png");
        if (File.Exists(cached))
        {
            return cached;
        }

        try
        {
            Directory.CreateDirectory(_iconsDir);
            var hIcon = ExtractIcon(request, size);
            if (hIcon == nint.Zero)
            {
                return null;
            }

            try
            {
                using var icon = Icon.FromHandle(hIcon);
                using var bitmap = icon.ToBitmap();

                // 统一缩放到目标尺寸
                using var scaled = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(scaled))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);
                    g.DrawImage(bitmap, 0, 0, size, size);
                }

                // 先写临时文件再原子替换：多个 EnsureIconAsync 并发（启动台 + Dock）时
                // GetCachedPath / 另一线程不会读到写了一半的 PNG。
                var temp = cached + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    scaled.Save(temp, ImageFormat.Png);
                    File.Move(temp, cached, overwrite: true);
                }
                catch
                {
                    // 另一线程可能已先写完同名缓存；有成品就用，没有则交给外层返回 null。
                    if (!File.Exists(cached))
                    {
                        throw;
                    }
                }
                finally
                {
                    try
                    {
                        if (File.Exists(temp))
                        {
                            File.Delete(temp);
                        }
                    }
                    catch
                    {
                        // 忽略临时文件清理失败
                    }
                }
            }
            finally
            {
                // SHDefExtractIconW / SHGetFileInfo 返回的 HICON 归调用方所有，必须 DestroyIcon。
                NativeMethods.DestroyIcon(hIcon);
            }

            return cached;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>清理全部图标缓存（含残留临时文件）。</summary>
    public void ClearCache()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_iconsDir, "*.png"))
            {
                try { File.Delete(file); } catch { /* 单个失败继续 */ }
            }

            foreach (var temp in Directory.EnumerateFiles(_iconsDir, "*.tmp"))
            {
                try { File.Delete(temp); } catch { /* 忽略 */ }
            }
        }
        catch
        {
            // 忽略清理失败
        }
    }

    /// <summary>
    /// 清理不再使用的图标缓存：只保留 <paramref name="activeIconSources"/>（目录 App 的 IconKey、
    /// 已移除应用、Dock 路径等）按当前文件状态计算出的键对应 PNG，其余旧版本/已卸载应用的 PNG 删除。
    /// 正在被引用的文件、以及刚刚生成/仍在写入的临时文件不会被删除；删除失败（文件被占用）静默跳过，
    /// 下次刷新/退出时可再清理。
    /// </summary>
    public void PruneUnused(IEnumerable<string?> activeIconSources, int size = 48)
    {
        try
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (activeIconSources is not null)
            {
                foreach (var source in activeIconSources)
                {
                    var request = BuildRequest(source, size);
                    if (request is not null)
                    {
                        keep.Add(request.Key + ".png");
                    }
                }
            }

            if (!Directory.Exists(_iconsDir))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(_iconsDir, "*.png"))
            {
                var name = Path.GetFileName(file);
                if (keep.Contains(name))
                {
                    continue;
                }

                try
                {
                    File.Delete(file);
                }
                catch
                {
                    // 被 UI 占用的文件下次再清
                }
            }

            // 只清 10 分钟前的残留临时文件，避免误删另一个线程正在写的文件。
            var tempCutoff = DateTime.UtcNow - TimeSpan.FromMinutes(10);
            foreach (var temp in Directory.EnumerateFiles(_iconsDir, "*.tmp"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(temp) < tempCutoff)
                    {
                        File.Delete(temp);
                    }
                }
                catch
                {
                    // 忽略
                }
            }
        }
        catch
        {
            // 清理失败不影响主流程
        }
    }

    #region 缓存键 / 请求解析

    /// <summary>一次图标生成所需的全部信息；GetCachedPath 与 EnsureIcon 都只经由 BuildRequest 计算键。</summary>
    private sealed record IconRequest(string SourcePath, string ExtractPath, int ExtractIndex, bool IsShortcut, string Key);

    private static IconRequest? BuildRequest(string? sourcePath, int size)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || size <= 0)
        {
            return null;
        }

        // 统一解析 "path,index" 令牌；旧数据的纯路径 => index 0；负索引表示资源 ID。
        var spec = IconSourceSpec.Parse(sourcePath);
        if (string.IsNullOrEmpty(spec.Path))
        {
            return null;
        }

        return IsShortcutPath(spec.Path)
            ? BuildShortcutRequest(spec.Path, spec.Index, size)
            : BuildFileRequest(spec.Path, spec.Index, size);
    }

    private static IconRequest? BuildFileRequest(string path, int index, int size)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        long mtime;
        long length;
        try
        {
            var info = new FileInfo(path);
            mtime = info.LastWriteTimeUtc.Ticks;
            length = info.Length;
        }
        catch
        {
            return null;
        }

        var key = ComputeKey(
            CacheVersion,
            "file",
            KeyPath(path),
            index.ToString(CultureInfo.InvariantCulture),
            size.ToString(CultureInfo.InvariantCulture),
            mtime.ToString(CultureInfo.InvariantCulture),
            length.ToString(CultureInfo.InvariantCulture));

        return new IconRequest(path, path, index, false, key);
    }

    private static IconRequest? BuildShortcutRequest(string lnkPath, int tokenIndex, int size)
    {
        if (!File.Exists(lnkPath))
        {
            return null;
        }

        long lnkMtime;
        long lnkLength;
        try
        {
            var lnkInfo = new FileInfo(lnkPath);
            lnkMtime = lnkInfo.LastWriteTimeUtc.Ticks;
            lnkLength = lnkInfo.Length;
        }
        catch
        {
            return null;
        }

        ShortcutInfo? link = null;
        try
        {
            link = ShellLinkFactory.Resolve(lnkPath);
        }
        catch
        {
            // 解析失败：回退到 .lnk 自身的 Shell 图标
        }

        var targetRaw = link?.TargetPath?.Trim().Trim('"');
        var targetPath = ResolveTargetPath(targetRaw);
        var targetExists = targetPath is not null && File.Exists(targetPath);
        var targetMtime = 0L;
        var targetLength = 0L;
        if (targetExists)
        {
            try
            {
                var targetInfo = new FileInfo(targetPath!);
                targetMtime = targetInfo.LastWriteTimeUtc.Ticks;
                targetLength = targetInfo.Length;
            }
            catch
            {
                targetExists = false;
            }
        }

        // 有效图标来源：快捷方式自定义 IconLocation 优先，否则目标 exe；都不可用时用 .lnk 自身。
        var (iconPath, iconIndex) = ResolveShortcutIcon(targetRaw, link?.IconLocation);
        var iconExists = !string.IsNullOrEmpty(iconPath) && File.Exists(iconPath);
        var iconMtime = 0L;
        var iconLength = 0L;
        if (iconExists)
        {
            try
            {
                var iconInfo = new FileInfo(iconPath);
                iconMtime = iconInfo.LastWriteTimeUtc.Ticks;
                iconLength = iconInfo.Length;
            }
            catch
            {
                iconExists = false;
            }
        }

        string extractPath;
        int extractIndex;
        if (iconExists)
        {
            extractPath = iconPath;
            extractIndex = iconIndex;
        }
        else if (targetExists)
        {
            extractPath = targetPath!;
            extractIndex = 0;
        }
        else
        {
            extractPath = lnkPath;
            extractIndex = 0;
        }

        // 键里同时覆盖：令牌本身（路径+索引）、.lnk 的 mtime/长度、解析出的目标 exe 路径+mtime+长度、
        // 有效图标路径+索引+mtime+长度、最终用于提取的路径+索引、尺寸、版本。
        // 任意一项变化（快捷方式换图标、目标 exe 升级、ico 被替换）都会得到新键，旧 PNG 自然失效。
        var key = ComputeKey(
            CacheVersion,
            "lnk",
            KeyPath(lnkPath),
            tokenIndex.ToString(CultureInfo.InvariantCulture),
            size.ToString(CultureInfo.InvariantCulture),
            lnkMtime.ToString(CultureInfo.InvariantCulture),
            lnkLength.ToString(CultureInfo.InvariantCulture),
            "t",
            KeyPath(targetPath ?? string.Empty),
            targetMtime.ToString(CultureInfo.InvariantCulture),
            targetLength.ToString(CultureInfo.InvariantCulture),
            "i",
            KeyPath(iconPath ?? string.Empty),
            iconIndex.ToString(CultureInfo.InvariantCulture),
            iconMtime.ToString(CultureInfo.InvariantCulture),
            iconLength.ToString(CultureInfo.InvariantCulture),
            "x",
            KeyPath(extractPath),
            extractIndex.ToString(CultureInfo.InvariantCulture));

        return new IconRequest(lnkPath, extractPath, extractIndex, true, key);
    }

    private static string ComputeKey(params string[] parts)
    {
        var joined = string.Join(KeySeparator, parts);
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(joined)))[..16];
    }

    /// <summary>键内路径统一小写，避免同一文件因大小写不同产生两份缓存。</summary>
    private static string KeyPath(string path) => path.Trim().Trim('"').ToLowerInvariant();

    private static bool IsShortcutPath(string path) =>
        path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    /// <summary>规范化目标路径（展开环境变量、绝对路径规范化）；AUMID 等非路径目标保持原样。</summary>
    private static string? ResolveTargetPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var expanded = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        if (expanded.Length == 0)
        {
            return null;
        }

        try
        {
            return Path.IsPathFullyQualified(expanded) ? Path.GetFullPath(expanded) : expanded;
        }
        catch
        {
            return expanded;
        }
    }

    /// <summary>
    /// 解析快捷方式的有效图标 (路径, 索引)。目标为绝对路径时复用共享契约 IconSourceSpec.FromShortcut；
    /// 目标不是本地文件（AUMID 快捷方式）时避免 GetFullPath 把 AUMID 拼成假路径。
    /// </summary>
    private static (string Path, int Index) ResolveShortcutIcon(string? targetRaw, string? iconLocation)
    {
        var target = targetRaw?.Trim().Trim('"') ?? string.Empty;
        if (target.Length > 0 && LooksLikeAbsolutePath(target))
        {
            var spec = IconSourceSpec.FromShortcut(target, iconLocation);
            return (spec.Path, spec.Index);
        }

        var raw = iconLocation?.Trim().Trim('"') ?? string.Empty;
        if (raw.Length == 0)
        {
            return (target, 0);
        }

        if (raw[0] == ',')
        {
            return (target, ParseIndex(raw[1..]));
        }

        var comma = raw.LastIndexOf(',');
        if (comma > 0 && int.TryParse(raw[(comma + 1)..].Trim(), out var index))
        {
            var iconPart = raw[..comma].Trim().Trim('"');
            if (iconPart.Length == 0)
            {
                return (target, index);
            }

            return (IconSourceSpec.Parse(iconPart).Path, index);
        }

        return (IconSourceSpec.Parse(raw).Path, 0);
    }

    private static int ParseIndex(string value) =>
        int.TryParse(value.Trim(), out var index) ? index : 0;

    private static bool LooksLikeAbsolutePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
            return expanded.Length > 0 && Path.IsPathFullyQualified(expanded);
        }
        catch
        {
            return false;
        }
    }

    #endregion

    #region 图标提取

    private static nint ExtractIcon(IconRequest request, int size)
    {
        // 1) 指定「图标文件 + 索引」：exe/dll 资源索引（含负数资源 ID）、.ico；
        //    SHDefExtractIconW 能按目标尺寸拿到清晰的大图标，也支持自定义图标位置。
        if (!string.IsNullOrEmpty(request.ExtractPath) && File.Exists(request.ExtractPath))
        {
            var icon = TryExtractAtIndex(request.ExtractPath, request.ExtractIndex, size);
            if (icon != nint.Zero)
            {
                return icon;
            }
        }

        // 2) 回退 SHGetFileInfo（不叠加快捷方式箭头）：chrome_proxy/nvm 等无图标资源 exe、
        //    .lnk/AUMID 壳链接，以及 SHDefExtractIconW 不支持的格式。
        if (!string.IsNullOrEmpty(request.ExtractPath) && File.Exists(request.ExtractPath))
        {
            var icon = TryGetShellIcon(request.ExtractPath);
            if (icon != nint.Zero)
            {
                return icon;
            }
        }

        if (request.IsShortcut
            && !string.Equals(request.SourcePath, request.ExtractPath, StringComparison.OrdinalIgnoreCase)
            && File.Exists(request.SourcePath))
        {
            return TryGetShellIcon(request.SourcePath);
        }

        return nint.Zero;
    }

    /// <summary>SHDefExtractIconW 取 HICON；调用方负责 DestroyIcon。失败时清理已返回的句柄并返回 0。</summary>
    private static nint TryExtractAtIndex(string path, int index, int size)
    {
        nint large = nint.Zero;
        nint small = nint.Zero;
        try
        {
            var clamped = Math.Clamp(size, 1, 256);
            var iconSize = (uint)((clamped & 0xFFFF) | ((clamped & 0xFFFF) << 16));
            var hr = NativeMethods.SHDefExtractIconW(path, index, 0, out large, out small, iconSize);
            if (hr < 0)
            {
                if (large != nint.Zero) NativeMethods.DestroyIcon(large);
                if (small != nint.Zero) NativeMethods.DestroyIcon(small);
                return nint.Zero;
            }

            if (large != nint.Zero)
            {
                if (small != nint.Zero)
                {
                    NativeMethods.DestroyIcon(small);
                }
                return large;
            }

            return small;
        }
        catch
        {
            if (large != nint.Zero) NativeMethods.DestroyIcon(large);
            if (small != nint.Zero) NativeMethods.DestroyIcon(small);
            return nint.Zero;
        }
    }

    private static nint TryGetShellIcon(string path)
    {
        try
        {
            var info = new NativeMethods.SHFILEINFO();
            // 不加 SHGFI_ADDOVERLAYS：那个标志会主动叠加快捷方式小箭头
            var flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON;
            var ret = NativeMethods.SHGetFileInfo(
                path, 0, ref info,
                (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(), flags);
            return ret == nint.Zero ? nint.Zero : info.hIcon;
        }
        catch
        {
            return nint.Zero;
        }
    }

    #endregion
}
