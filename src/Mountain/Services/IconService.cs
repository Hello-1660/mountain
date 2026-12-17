using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Mountain.Interop;

namespace Mountain.Services;

/// <summary>
/// 图标提取与缓存。用 Win32 SHGetFileInfo 取 HICON 转 PNG——不走 WinRT 文件 API，
/// 避免 MSIX 打包应用访问 C:\Program Files 等路径时的文件系统权限拦截。
/// 缓存键 = 路径 + 修改时间 + 尺寸，缓存可一键清理。
/// </summary>
public sealed class IconService
{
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
    /// 计算某个来源对应的缓存键（供 UI 直接查已生成的缓存，避免重复生成/串图）。
    /// </summary>
    public string? GetCachedPath(string? sourcePath, int size = 48)
    {
        if (string.IsNullOrEmpty(sourcePath))
        {
            return null;
        }

        var exists = File.Exists(sourcePath);
        var stamp = (exists ? File.GetLastWriteTimeUtc(sourcePath).Ticks.ToString() : "lnk") + "|v2";
        var key = ComputeKey(sourcePath, stamp, size);
        var cached = Path.Combine(_iconsDir, key + ".png");
        return File.Exists(cached) ? cached : null;
    }

    private static string ComputeKey(string path, string stamp, int size) =>
        Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes($"{path}|{stamp}|{size}")))[..16];

    private string? EnsureIcon(string? filePath, int size)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return null;
        }

        // 快捷方式本身可取图标；exe/其它文件需存在
        var exists = File.Exists(filePath);
        if (!exists && !filePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            // v2=不叠加快捷方式箭头（改键使旧带箭头缓存失效）
            var stamp = (exists ? File.GetLastWriteTimeUtc(filePath).Ticks.ToString() : "lnk") + "|v2";
            var key = ComputeKey(filePath, stamp, size);
            var cached = Path.Combine(_iconsDir, key + ".png");
            if (File.Exists(cached))
            {
                return cached;
            }

            // 优先解析 .lnk 的真实目标取图标，避免拿到带快捷方式箭头的图标
            var iconSource = filePath;
            if (filePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var link = Interop.ShellLinkFactory.Resolve(filePath);
                    if (!string.IsNullOrEmpty(link?.TargetPath) && File.Exists(link.TargetPath))
                    {
                        iconSource = link.TargetPath;
                    }
                }
                catch { /* 解析失败则用 .lnk 自身 */ }
            }

            var info = new NativeMethods.SHFILEINFO();
            // 不加 SHGFI_ADDOVERLAYS：那个标志会主动叠加快捷方式小箭头
            var flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON;
            var ret = NativeMethods.SHGetFileInfo(
                iconSource, 0, ref info,
                (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(), flags);

            if (ret == nint.Zero || info.hIcon == nint.Zero)
            {
                return null;
            }

            try
            {
                using var icon = Icon.FromHandle(info.hIcon);
                using var bitmap = icon.ToBitmap();

                // 统一缩放到目标尺寸
                using var scaled = new Bitmap(size, size);
                using (var g = Graphics.FromImage(scaled))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(bitmap, 0, 0, size, size);
                }
                scaled.Save(cached, ImageFormat.Png);
            }
            finally
            {
                NativeMethods.DestroyIcon(info.hIcon);
            }

            return cached;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>清理全部图标缓存。</summary>
    public void ClearCache()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_iconsDir, "*.png"))
            {
                File.Delete(file);
            }
        }
        catch
        {
            // 忽略清理失败
        }
    }
}
