using Mountain.Data;
using Mountain.Models;

namespace Mountain.Services;

/// <summary>
/// 目录缓存失效策略：把「什么时候必须重扫」集中在一处，供 <see cref="CatalogService.IsStale"/>
/// 与 App 周期看门狗共享，避免服务层/UI 层判断不一致。
///
/// 失效条件（按代价从低到高）：
/// 1. ScannedAt 缺失 / 超过 maxAge（默认 5 分钟）；
/// 2. 目录版本旧于 <see cref="CurrentCatalogVersion"/>（旧版缓存没有 stamps，启动后重扫一次）；
/// 3. Win32 条目的快捷方式 / 目标 exe / 有效图标文件在扫描后被删除或修改。
///
/// 设计约束（避免看门狗死循环）：
/// - 只有 stamp &gt; 0 才做存在性/时间戳校验。stamp == 0 表示扫描时该文件就已知缺失
///   （例如被卸载但保留的手动项，或 AUMID 快捷方式没有对应文件），不能因此反复重扫；
///   这类条目的兜底是 maxAge 到期后的周期刷新。
/// - 商店应用（Packaged / 只有 AUMID）不做逐文件校验，其安装/卸载由 maxAge 周期刷新兜底。
/// - 任何 IO 异常都按「过期」处理（宁可多扫一次，也不能永远用坏缓存）。
/// </summary>
public static class CatalogCachePolicy
{
    /// <summary>目录结构版本：3 起持久化目标/快捷方式/图标文件戳；更旧的缓存直接视为过期。</summary>
    public const int CurrentCatalogVersion = CatalogFile.CurrentVersion;

    /// <summary>看门狗轮询间隔（秒级校验，IO 很轻，20s 足够及时）。</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(20);

    /// <summary>目录最大可信时长；兜底捕获未触发 watcher 的变化（停机安装、包安装/卸载等）。</summary>
    public static readonly TimeSpan MaxCacheAge = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 判断目录缓存是否已过期、需要重新扫描。
    /// </summary>
    /// <param name="catalog">当前内存/磁盘中的目录快照；null 视为过期。</param>
    /// <param name="now">当前时间（便于测试注入）。</param>
    /// <param name="maxAge">最大缓存时长；超过则过期。</param>
    public static bool IsStale(CatalogFile? catalog, DateTimeOffset now, TimeSpan maxAge)
    {
        if (catalog is null)
        {
            return true;
        }

        // 最大可信时长非正数：任何缓存都已「过期」（也便于测试验证年龄判断已接入）。
        if (maxAge <= TimeSpan.Zero)
        {
            return true;
        }

        try
        {
            if (catalog.ScannedAt <= 0 || catalog.Version < CurrentCatalogVersion)
            {
                return true;
            }

            if (!IsAgeFresh(catalog.ScannedAt, now, maxAge))
            {
                return true;
            }

            var apps = catalog.Apps;
            if (apps is null)
            {
                return true;
            }

            foreach (var app in apps)
            {
                if (app is null || IsPackaged(app))
                {
                    continue;
                }

                if (IsAppStale(app))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            // 权限/IO 异常等：按过期处理，交给重扫（重扫内部同样有兜底）。
            return true;
        }
    }

    private static bool IsAgeFresh(long scannedAtMs, DateTimeOffset now, TimeSpan maxAge)
    {
        DateTimeOffset scannedAt;
        try
        {
            scannedAt = DateTimeOffset.FromUnixTimeMilliseconds(scannedAtMs);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        var age = now - scannedAt;
        if (age > maxAge)
        {
            return false;
        }

        // 系统时钟被大幅回拨时，扫描时间会「来自未来」；同样视为过期，重扫后时间戳会回到当前。
        if (age < TimeSpan.Zero && age.Negate() > maxAge)
        {
            return false;
        }

        return true;
    }

    private static bool IsAppStale(ScannedAppDto app)
    {
        // 快捷方式（.lnk）：被删除或内容（目标/参数/图标位置）被修改。
        if (IsMissingOrChanged(app.Path, app.ShortcutStamp))
        {
            return true;
        }

        // 真实启动目标 exe：被移动/删除，或 exe 内嵌图标随版本更新。
        if (IsMissingOrChanged(app.TargetPath, app.TargetStamp))
        {
            return true;
        }

        // 有效图标文件（自定义 .ico / 带索引的 exe/dll）：被删除或修改。
        if (app.IconStamp > 0)
        {
            var iconPath = IconSourceSpec.Parse(app.IconKey, app.TargetPath).Path;
            if (IsMissingOrChanged(iconPath, app.IconStamp))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// stamp &gt; 0 时校验存在性与修改时间；stamp == 0 视为「扫描时已知缺失/不适用」，不做判断。
    /// 时间戳与 CatalogService 写入时一致：<see cref="File.GetLastWriteTimeUtc(string)"/> 的 Ticks。
    /// </summary>
    private static bool IsMissingOrChanged(string? path, long stamp)
    {
        if (stamp <= 0)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        if (!File.Exists(path))
        {
            return true;
        }

        return File.GetLastWriteTimeUtc(path).Ticks != stamp;
    }

    /// <summary>
    /// 是否跳过逐文件校验：只有「没有本地 Path」的商店应用才跳过。
    /// AUMID 目标快捷方式（如 ChatGPT.lnk）虽然也是 Kind=Packaged + Aumid，但带有真实 Path/.lnk、
    /// ShortcutStamp 与 IconStamp，必须进 <see cref="IsAppStale"/> 校验，否则删改该 .lnk 后看门狗不会重扫。
    /// </summary>
    private static bool IsPackaged(ScannedAppDto app)
    {
        if (string.Equals(app.Kind, nameof(AppEntryKind.Packaged), StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrEmpty(app.Path);
        }

        // 旧目录/异常数据：Aumid 有值但没写 Kind 且没有 Path，同样视为商店应用。
        return !string.IsNullOrEmpty(app.Aumid) && string.IsNullOrEmpty(app.Path);
    }
}
