using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mountain.Data;
using Mountain.Models;
using Mountain.Services;

namespace Mountain.ViewModels;

/// <summary>
/// 启动台主 ViewModel。UI 阶段用 SampleData 填充，后端阶段由 CatalogService 替换数据源。
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly ThemeService _themeService;

    /// <summary>全部应用（扫描目录 / 示例数据）。</summary>
    private readonly List<AppEntry> _allEntries;

    /// <summary>分组定义。</summary>
    public ObservableCollection<AppGroup> Groups { get; } = new();

    /// <summary>当前分组显示的应用（搜索/分组过滤后的结果）。</summary>
    public ObservableCollection<AppEntry> VisibleEntries { get; } = new();

    /// <summary>便捷启动区的固定应用（前 N 个）。</summary>
    public ObservableCollection<AppEntry> PinnedEntries { get; } = new();

    /// <summary>导航项（内置 + 自定义分组），含显示名与字形图标。</summary>
    public ObservableCollection<NavItem> NavItems { get; } = new();

    public MainViewModel()
    {
        var services = App.Services;
        _themeService = services?.Theme ?? new ThemeService();

        // 优先用真实扫描数据；目录为空时回退示例数据（便于首次启动/调试）
        var catalog = services?.Catalog.Load();
        if (catalog is not null && catalog.Apps.Count > 0)
        {
            _allEntries = catalog.Apps.Select(ToAppEntry).ToList();
        }
        else
        {
            _allEntries = SampleData.CreateEntries();
        }

        var groups = LoadGroups(services);
        foreach (var g in groups)
        {
            Groups.Add(g);
        }

        BuildNavItems();

        SelectedNavId = BuiltInGroups.All;
        RefreshVisibleEntries();
        BuildPinned();
    }

    /// <summary>从持久化 DTO 转换为 UI 实体。</summary>
    private static AppEntry ToAppEntry(ScannedAppDto dto)
    {
        var kind = Enum.TryParse<AppEntryKind>(dto.Kind, out var k) ? k : AppEntryKind.Win32;
        return new AppEntry
        {
            Id = dto.Id,
            Aumid = dto.Aumid,
            Kind = kind,
            Path = dto.Path,
            Arguments = dto.Arguments,
            WorkingDirectory = dto.WorkingDirectory,
            DisplayName = dto.Name,
            OriginalName = dto.Name,
            IconPath = string.IsNullOrEmpty(dto.IconKey) ? null : dto.IconKey,
            Source = dto.Source,
            IsManual = dto.Manual,
            IsValid = dto.Valid
        };
    }

    /// <summary>读取用户分组：有持久化用之，否则示例分组。</summary>
    private static List<AppGroup> LoadGroups(AppServices? services)
    {
        var store = services?.Store.LoadStore();
        if (store is not null && store.Groups.Count > 0)
        {
            return store.Groups.Select(g => new AppGroup
            {
                Id = g.Id,
                Name = g.Name,
                IsBuiltIn = g.Id.StartsWith("mountain-", StringComparison.Ordinal),
                EntryIds = g.Paths.ToList()
            }).ToList();
        }

        return SampleData.CreateGroups();
    }

    #region 导航

    public partial class NavItem : ObservableObject
    {
        public required string Id { get; init; }
        public required string Label { get; init; }
        public required string Glyph { get; init; }

        [ObservableProperty]
        public partial bool IsSelected { get; set; }
    }

    [ObservableProperty]
    public partial string SelectedNavId { get; set; } = BuiltInGroups.All;

    partial void OnSelectedNavIdChanged(string value)
    {
        foreach (var item in NavItems)
        {
            item.IsSelected = item.Id == value;
        }

        SearchText = string.Empty;
        RefreshVisibleEntries();
    }

    private void BuildNavItems()
    {
        NavItems.Clear();
        NavItems.Add(new NavItem { Id = BuiltInGroups.All, Label = "全部应用", Glyph = "\uE71D" });
        NavItems.Add(new NavItem { Id = BuiltInGroups.Pinned, Label = "便捷启动", Glyph = "\uE718" });
        NavItems.Add(new NavItem { Id = BuiltInGroups.Recent, Label = "最近使用", Glyph = "\uE81C" });
        NavItems.Add(new NavItem { Id = BuiltInGroups.Frequent, Label = "启动最多", Glyph = "\uE9D9" });
        foreach (var g in Groups.Where(g => !g.IsBuiltIn))
        {
            NavItems.Add(new NavItem { Id = g.Id, Label = g.Name, Glyph = "\uE7B8" });
        }
        // 选中态初始化
        foreach (var item in NavItems)
        {
            item.IsSelected = item.Id == SelectedNavId;
        }
    }

    #endregion

    #region 搜索与筛选

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    partial void OnSearchTextChanged(string value) => RefreshVisibleEntries();

    private void RefreshVisibleEntries()
    {
        VisibleEntries.Clear();

        IEnumerable<AppEntry> source = SelectedNavId switch
        {
            BuiltInGroups.Pinned => GetGroupEntries(BuiltInGroups.Pinned),
            BuiltInGroups.Recent => _allEntries.Where(e => e.IsValid).Take(9),
            BuiltInGroups.Frequent => _allEntries.Where(e => e.IsValid),
            BuiltInGroups.All => _allEntries,
            _ => GetGroupEntries(SelectedNavId)
        };

        var query = SearchText.Trim();
        if (!string.IsNullOrEmpty(query))
        {
            source = source.Where(e =>
                e.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (e.Alias?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (e.Path?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        foreach (var entry in source)
        {
            VisibleEntries.Add(entry);
        }
    }

    private IEnumerable<AppEntry> GetGroupEntries(string groupId)
    {
        var group = Groups.FirstOrDefault(g => g.Id == groupId);
        if (group is null)
        {
            return Enumerable.Empty<AppEntry>();
        }

        return group.EntryIds
            .Select(id => _allEntries.FirstOrDefault(e => e.Id == id))
            .Where(e => e is not null)
            .Cast<AppEntry>();
    }

    private void BuildPinned()
    {
        PinnedEntries.Clear();
        foreach (var entry in GetGroupEntries(BuiltInGroups.Pinned).Take(8))
        {
            PinnedEntries.Add(entry);
        }
    }

    #endregion

    #region 选择

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial AppEntry? SelectedEntry { get; set; }

    public bool HasSelection => SelectedEntry is not null;

    #endregion

    #region 主题

    [ObservableProperty]
    public partial AppTheme CurrentTheme { get; set; } = AppTheme.System;

    partial void OnCurrentThemeChanged(AppTheme value) => _themeService.Apply(value);

    [RelayCommand]
    private void SetThemeLight() => CurrentTheme = AppTheme.Light;

    [RelayCommand]
    private void SetThemeDark() => CurrentTheme = AppTheme.Dark;

    [RelayCommand]
    private void SetThemeSystem() => CurrentTheme = AppTheme.System;

    #endregion

    #region 启动（UI 阶段先占位，后端阶段接 LaunchService）

    public event Action<AppEntry>? LaunchRequested;

    [RelayCommand]
    private void Launch(AppEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        // 真实启动；失败时仍发事件供 UI 提示
        var services = App.Services;
        if (services is not null)
        {
            services.Launch.Launch(entry);
        }

        LaunchRequested?.Invoke(entry);
    }

    #endregion
}
