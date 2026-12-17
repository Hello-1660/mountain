namespace Mountain.Models;

/// <summary>
/// 内置分组的固定 Id。用户布局与代码都以这些常量引用。
/// </summary>
public static class BuiltInGroups
{
    public const string All = "mountain-all";
    public const string Pinned = "mountain-quick-launch";
    public const string Recent = "mountain-recent";
    public const string Frequent = "mountain-frequent";
}

/// <summary>
/// 应用分组。内置分组（全部/便捷/最近/最多）由系统维护，自定义分组由用户创建。
/// </summary>
public class AppGroup
{
    public required string Id { get; init; }

    public required string Name { get; set; }

    /// <summary>分组图标字形（Segoe Fluent Icons）；为空则用默认图标池按序分配。</summary>
    public string? IconGlyph { get; set; }

    /// <summary>
    /// 是否为系统内置分组（不可删除/重命名）。
    /// </summary>
    public bool IsBuiltIn { get; init; }

    /// <summary>
    /// 该分组内的条目 Id 有序列表（拖拽排序结果，持久化）。
    /// </summary>
    public List<string> EntryIds { get; init; } = new();
}
