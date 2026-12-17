using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Mountain.Services;

/// <summary>
/// 图标提取与缓存。用 WinRT StorageFile.GetThumbnailAsync 按 DPI 取尺寸（底层为 Shell 图标机制，
/// 等效 IShellItemImageFactory::GetImage），落盘缓存，缓存键 = 路径 + 修改时间。
/// 缓存可一键清理。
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
    /// 取应用图标，返回缓存文件路径；失败返回 null（UI 用字形回退）。
    /// </summary>
    public async Task<string?> EnsureIconAsync(string? filePath, int size = 48)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var lastWrite = File.GetLastWriteTimeUtc(filePath);
            var key = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes($"{filePath}|{lastWrite:O}|{size}")))[..16];
            var cached = Path.Combine(_iconsDir, key + ".png");
            if (File.Exists(cached))
            {
                return cached;
            }

            var storage = await StorageFile.GetFileFromPathAsync(filePath);
            var thumbnail = await storage.GetThumbnailAsync(
                ThumbnailMode.ListView, (uint)size,
                ThumbnailOptions.UseCurrentScale);

            if (thumbnail is null || thumbnail.Size == 0)
            {
                return null;
            }

            // StorageItemThumbnail 本身即 IRandomAccessStream
            using var fs = File.Create(cached);
            await thumbnail.AsStream().CopyToAsync(fs);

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
