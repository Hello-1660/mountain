namespace Mountain.Models;

/// <summary>
/// 单条启动使用记录。最近使用按 LastLaunchedAt 排序，启动最多按 LaunchCount 排序。
/// </summary>
public class UsageRecord
{
    /// <summary>
    /// 关联 AppEntry.Id（AUMID 或规范化路径）。
    /// </summary>
    public required string EntryId { get; init; }

    /// <summary>
    /// 累计启动次数。
    /// </summary>
    public int LaunchCount { get; set; }

    /// <summary>
    /// 最近一次启动时间（Unix 毫秒）。
    /// </summary>
    public long LastLaunchedAt { get; set; }

    /// <summary>
    /// 已加载的显示名快照，便于在目录尚未扫描完成时也能显示记录。
    /// </summary>
    public string? DisplayNameSnapshot { get; set; }
}
