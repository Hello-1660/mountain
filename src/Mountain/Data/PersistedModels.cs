using System.Text.Json.Serialization;

namespace Mountain.Data;

/// <summary>
/// 持久化数据模型。JSON 属性名与旧版 Tauri 应用保持一致，便于 LegacyMigrator 直接读取。
/// </summary>

/// <summary>store.json：用户布局（不可重建的用户资产）。</summary>
public class StoreFile
{
    [JsonPropertyName("dock")]
    public List<DockItemDto> Dock { get; set; } = new();

    [JsonPropertyName("groups")]
    public List<GroupDto> Groups { get; set; } = new();

    [JsonPropertyName("aliases")]
    public Dictionary<string, string> Aliases { get; set; } = new();

    [JsonPropertyName("ui")]
    public UiSettingsDto Ui { get; set; } = new();

    [JsonPropertyName("appOrder")]
    public List<string> AppOrder { get; set; } = new();

    [JsonPropertyName("version")]
    public int Version { get; set; } = 2;
}

public class DockItemDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("aumid")]
    public string? Aumid { get; set; }
}

public class GroupDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>分组图标（Segoe Fluent Icons 字形，可空=按顺序自动分配）。</summary>
    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("paths")]
    public List<string> Paths { get; set; } = new();
}

public class UiSettingsDto
{
    [JsonPropertyName("showRecent")]
    public bool ShowRecent { get; set; } = true;

    [JsonPropertyName("showFrequent")]
    public bool ShowFrequent { get; set; } = true;

    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "System";

    /// <summary>Dock 图标边长（DIP），可调。</summary>
    [JsonPropertyName("dockIconSize")]
    public int DockIconSize { get; set; } = 44;

    /// <summary>Dock 图标间距（DIP），可调。</summary>
    [JsonPropertyName("dockSpacing")]
    public int DockSpacing { get; set; } = 10;

    /// <summary>是否双击启动应用（默认单击启动）。</summary>
    [JsonPropertyName("launchOnDoubleClick")]
    public bool LaunchOnDoubleClick { get; set; }

    /// <summary>Dock 上次停靠位置（物理像素；-1 表示未手动移动，使用默认底部居中）。</summary>
    [JsonPropertyName("dockX")]
    public int DockX { get; set; } = -1;

    [JsonPropertyName("dockY")]
    public int DockY { get; set; } = -1;

    /// <summary>启动台窗口上次位置（物理像素；-1 表示未移动过，用系统默认位置）。</summary>
    [JsonPropertyName("launcherX")]
    public int LauncherX { get; set; } = -1;

    [JsonPropertyName("launcherY")]
    public int LauncherY { get; set; } = -1;
}

/// <summary>catalog.json：扫描索引缓存（可重建）。</summary>
public class CatalogFile
{
    [JsonPropertyName("apps")]
    public List<ScannedAppDto> Apps { get; set; } = new();

    [JsonPropertyName("scannedAt")]
    public long ScannedAt { get; set; }

    [JsonPropertyName("removed")]
    public List<string> Removed { get; set; } = new();

    /// <summary>被用户「从启动台移除」的应用详情（供“已移除的应用”列表查看/恢复）。</summary>
    [JsonPropertyName("removedApps")]
    public List<ScannedAppDto> RemovedApps { get; set; } = new();

    [JsonPropertyName("version")]
    public int Version { get; set; } = 2;
}

public class ScannedAppDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("aumid")]
    public string? Aumid { get; set; }

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "Win32";

    [JsonPropertyName("arguments")]
    public string? Arguments { get; set; }

    [JsonPropertyName("workingDirectory")]
    public string? WorkingDirectory { get; set; }

    [JsonPropertyName("iconKey")]
    public string? IconKey { get; set; }

    [JsonPropertyName("source")]
    public string? Source { get; set; }

    [JsonPropertyName("manual")]
    public bool Manual { get; set; }

    [JsonPropertyName("valid")]
    public bool Valid { get; set; } = true;
}

/// <summary>usage.json：使用记录。</summary>
public class UsageFile
{
    [JsonPropertyName("entries")]
    public List<UsageEntryDto> Entries { get; set; } = new();

    [JsonPropertyName("version")]
    public int Version { get; set; } = 2;
}

public class UsageEntryDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("count")]
    public int Count { get; set; }

    [JsonPropertyName("last")]
    public long Last { get; set; }
}
