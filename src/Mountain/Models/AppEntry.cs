using CommunityToolkit.Mvvm.ComponentModel;

namespace Mountain.Models;

/// <summary>
/// 应用条目——启动器的核心实体。
/// 稳定标识优先用 Aumid，其次用规范化路径；程序升级换安装目录时布局不失效。
/// 继承 ObservableObject 以便 UI 阶段直接绑定与实时更新。
/// </summary>
public partial class AppEntry : ObservableObject
{
    /// <summary>
    /// 稳定唯一键：商店应用为 AUMID，传统程序为规范化目标路径。
    /// 用户布局（固定项/分组/排序/别名）以此键关联，扫描重跑不会丢失。
    /// </summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>
    /// AppUserModelID。传统程序可能为空；商店应用必须，用于启动与运行状态判断。
    /// </summary>
    public string? Aumid { get; init; }

    /// <summary>
    /// 条目类型，决定启动路径。
    /// </summary>
    public AppEntryKind Kind { get; init; } = AppEntryKind.Win32;

    /// <summary>
    /// 目标路径（exe / .lnk / 文件夹 / 脚本）。商店应用通常为空。
    /// </summary>
    public string? Path { get; init; }

    /// <summary>
    /// 启动参数（来自 .lnk，启动时要原样带过去）。
    /// </summary>
    public string? Arguments { get; init; }

    /// <summary>
    /// 工作目录。很多程序依赖它才能正常启动，不可丢弃。
    /// </summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>
    /// 显示名（扫描得到或用户别名覆盖后的最终名）。
    /// </summary>
    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;


    /// <summary>
    /// 系统扫描的原始名称，用于"重置别名"与搜索。
    /// </summary>
    public string OriginalName { get; init; } = string.Empty;

    /// <summary>
    /// 用户别名。为空表示未设置；设置后覆盖 DisplayName。
    /// </summary>
    public string? Alias { get; set; }

    /// <summary>
    /// 图标提取来源：exe / .lnk 路径（或商店应用的包资源标识）。
    /// IconService 据此生成缓存 PNG。
    /// </summary>
    public string? IconSourcePath { get; init; }

    /// <summary>
    /// 图标缓存文件路径（PNG，位于 %LOCALAPPDATA%\Mountain\icons\）。
    /// 异步生成后会更新此属性，故为可观察属性。
    /// </summary>
    [ObservableProperty]
    public partial string? IconPath { get; set; }

    /// <summary>
    /// Segoe Fluent Icons 字形（U+E000–U+F8FF）。图标缓存缺失时的回退显示，
    /// 也是示例数据/内置项在无真实图标时的显示方式。
    /// </summary>
    public string? IconGlyph { get; init; }

    /// <summary>
    /// 回退图标的底色（可选，用于区分无图标应用）。
    /// </summary>
    public string? IconAccent { get; init; }

    /// <summary>
    /// 图标来源说明（调试/详情用）。
    /// </summary>
    public string? IconSource { get; init; }

    /// <summary>
    /// 是否为手动添加（重扫后保留）。
    /// </summary>
    public bool IsManual { get; init; }

    /// <summary>
    /// 目标是否仍有效（文件存在 / 包已安装）。失效项在最近/最多中过滤。
    /// </summary>
    [ObservableProperty]
    public partial bool IsValid { get; set; } = true;

    /// <summary>
    /// 用户是否隐藏（黑名单语义）。
    /// </summary>
    public bool IsHidden { get; set; }

    /// <summary>
    /// 来源标注：桌面 / 开始菜单 / AppsFolder / PackageManager / 手动。
    /// </summary>
    public string? Source { get; init; }

    /// <summary>Dock 磁贴（hover 高亮/点击命中区）边长（DIP），由 Dock 设置按图标大小动态赋值。</summary>
    [ObservableProperty]
    public partial double TileSize { get; set; } = 44;

    /// <summary>Dock 磁贴里图标本身的绘制边长（DIP）：hover 只放大磁贴，不放大图标。</summary>
    [ObservableProperty]
    public partial double IconRenderSize { get; set; } = 40;

    /// <summary>Dock 磁贴左右外边距，由 Dock 设置动态赋值。</summary>
    [ObservableProperty]
    public partial Microsoft.UI.Xaml.Thickness TileMargin { get; set; } =
        new Microsoft.UI.Xaml.Thickness(5, 0, 5, 0);
}
