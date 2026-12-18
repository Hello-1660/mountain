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

    /// <summary>全部应用（扫描目录 / 示例数据）。扫描完成后可整体替换。</summary>
    private List<AppEntry> _allEntries = new();

    /// <summary>分组定义。</summary>
    public ObservableCollection<AppGroup> Groups { get; } = new();

    /// <summary>当前分组显示的应用（搜索/分组过滤后的结果）。整体替换，避免逐条 Add 触发 N 次 UI 刷新。</summary>
    private ObservableCollection<AppEntry> _visibleEntries = new();

    public ObservableCollection<AppEntry> VisibleEntries
    {
        get => _visibleEntries;
        private set => SetProperty(ref _visibleEntries, value);
    }

    /// <summary>导航项（内置 + 自定义分组），含显示名与字形图标。</summary>
    public ObservableCollection<NavItem> NavItems { get; } = new();

    public MainViewModel()
    {
        var services = App.Services;
        _themeService = services?.Theme ?? new ThemeService();

        var groups = LoadGroups(services);
        foreach (var g in groups)
        {
            Groups.Add(g);
        }

        BuildNavItems();
        SelectedNavId = BuiltInGroups.All;

        ReloadFromCatalog();

        // 扫描完成后刷新数据（首次扫描/目录变化）
        App.CatalogChanged += OnCatalogChanged;

        // 设置项：是否双击启动（存储变化时同步）
        LaunchOnDoubleClick = services?.Store.LoadStore().Ui.LaunchOnDoubleClick == true;
        App.StoreChanged += OnStoreSettingsChanged;
    }

    /// <summary>是否双击启动应用（默认单击启动）。</summary>
    public bool LaunchOnDoubleClick { get; private set; }

    private void OnStoreSettingsChanged()
    {
        LaunchOnDoubleClick = App.Services?.Store.LoadStore().Ui.LaunchOnDoubleClick == true;
    }

    /// <summary>从目录重建应用列表并刷新视图，然后异步加载图标。</summary>
    private void ReloadFromCatalog()
    {
        var services = App.Services;
        var catalog = services?.Catalog.Load();
        _allEntries = catalog is not null && catalog.Apps.Count > 0
            ? catalog.Apps.Select(ToAppEntry).ToList()
            : SampleData.CreateEntries();

        // 重建 Id 索引（分组切换时快速查找）
        _entryById = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _allEntries)
        {
            _entryById.TryAdd(entry.Id, entry);
        }

        // 同步套用已缓存的图标，避免每次刷新都先闪一下字形回退
        var icons = services?.Icons;
        if (icons is not null)
        {
            foreach (var entry in _allEntries.Where(e => !string.IsNullOrEmpty(e.IconSourcePath)))
            {
                entry.IconPath = icons.GetCachedPath(entry.IconSourcePath);
            }
        }

        RefreshVisibleEntries();

        if (services is not null)
        {
            _ = LoadIconsAsync(services);
        }
    }

    private void OnCatalogChanged()
    {
        // 事件在 UI 线程触发（App.ScanAndNotifyAsync 经 DispatcherQueue）
        ReloadFromCatalog();
    }

    /// <summary>外部修改 catalog（如从“已移除的应用”恢复条目）后刷新视图。</summary>
    public void RefreshFromCatalog() => ReloadFromCatalog();

    /// <summary>
    /// 为有提取来源的应用生成图标缓存，生成后回填 IconPath 触发 UI 刷新。
    /// </summary>
    private async Task LoadIconsAsync(AppServices services)
    {
        var dispatcher = App.DispatcherQueue;
        foreach (var entry in _allEntries.Where(e =>
                     !string.IsNullOrEmpty(e.IconSourcePath) && e.IconPath is null))
        {
            try
            {
                var cached = await services.Icons.EnsureIconAsync(entry.IconSourcePath);
                if (cached is not null)
                {
                    if (dispatcher is not null)
                    {
                        dispatcher.TryEnqueue(() => entry.IconPath = cached);
                    }
                    else
                    {
                        entry.IconPath = cached;
                    }
                }
            }
            catch
            {
                // 单个图标失败不影响其它
            }
        }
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
            IconSourcePath = string.IsNullOrEmpty(dto.IconKey) ? null : dto.IconKey,
            IconGlyph = kind == AppEntryKind.Packaged ? "\uE7F0" : "\uE7C5",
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
                IconGlyph = g.Icon,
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

        // SearchText 非空时清空会触发 OnSearchTextChanged → 刷新；否则直接刷新，避免刷两次
        if (!string.IsNullOrEmpty(SearchText))
        {
            SearchText = string.Empty;
        }
        else
        {
            RefreshVisibleEntries();
        }
    }

    /// <summary>分组图标池：每个分组按顺序分配不同字形，折叠时也能区分。</summary>
    private static readonly string[] GroupGlyphs =
    {
        "\uE8B7", // 文件夹
        "\uE734", // 星标
        "\uE774", // 世界
        "\uE8A5", // 文档
        "\uE7FC", // 游戏
        "\uE713", // 设置/工具
        "\uE8D6", // 音乐
        "\uE7B8"  // 集合
    };

    private void BuildNavItems()
    {
        NavItems.Clear();
        NavItems.Add(new NavItem { Id = BuiltInGroups.All, Label = "全部应用", Glyph = "\uE71D" });
        var gi = 0;
        foreach (var g in Groups.Where(g => !g.IsBuiltIn))
        {
            // 分组自定义了图标就用它；未指定则按序分配默认字形池
            var glyph = string.IsNullOrEmpty(g.IconGlyph)
                ? GroupGlyphs[gi % GroupGlyphs.Length]
                : g.IconGlyph!;
            NavItems.Add(new NavItem
            {
                Id = g.Id,
                Label = g.Name,
                Glyph = glyph
            });
            gi++;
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

    /// <summary>Id → 条目索引，供分组快速查找（避免每次分组切换 O(n*m)）。</summary>
    private Dictionary<string, AppEntry> _entryById = new(StringComparer.OrdinalIgnoreCase);

    private void RefreshVisibleEntries()
    {
        IEnumerable<AppEntry> source = SelectedNavId switch
        {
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

        // 整体替换集合：一次性通知 UI，避免 Clear + 逐条 Add 造成多次布局重排/卡顿
        VisibleEntries = new ObservableCollection<AppEntry>(source);
    }

    private IEnumerable<AppEntry> GetGroupEntries(string groupId)
    {
        var group = Groups.FirstOrDefault(g => g.Id == groupId);
        if (group is null)
        {
            return Enumerable.Empty<AppEntry>();
        }

        var result = new List<AppEntry>(group.EntryIds.Count);
        foreach (var id in group.EntryIds)
        {
            if (_entryById.TryGetValue(id, out var entry))
            {
                result.Add(entry);
            }
        }
        return result;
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

    #region 右键菜单（替代常驻详情面板）

    /// <summary>当前右键菜单目标项。</summary>
    [ObservableProperty]
    public partial AppEntry? MenuTarget { get; set; }

    private bool IsPinned(AppEntry entry)
    {
        var store = App.Services?.Store.LoadStore();
        return store?.Dock.Any(d =>
            string.Equals(d.Id, entry.Id, StringComparison.OrdinalIgnoreCase)) == true;
    }

    [RelayCommand]
    private void PinToDock()
    {
        if (MenuTarget is null || App.Services is null)
        {
            return;
        }

        var store = App.Services.Store.LoadStore();
        // 同一应用可能以不同 id（桌面 lnk / exe）存在，按 id 或 path 任一命中都视为已固定
        if (store.Dock.Any(d =>
                string.Equals(d.Id, MenuTarget.Id, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(d.Path) && !string.IsNullOrEmpty(MenuTarget.Path) &&
                 string.Equals(d.Path, MenuTarget.Path, StringComparison.OrdinalIgnoreCase))))
        {
            return;
        }

        store.Dock.Add(new Data.DockItemDto
        {
            Id = MenuTarget.Id,
            Path = MenuTarget.Path,
            Title = MenuTarget.DisplayName,
            Aumid = MenuTarget.Aumid
        });
        App.Services.Store.SaveStore(store);
        RefreshVisibleEntries();
    }

    [RelayCommand]
    private void UnpinFromDock()
    {
        if (MenuTarget is null || App.Services is null)
        {
            return;
        }

        var store = App.Services.Store.LoadStore();
        store.Dock.RemoveAll(d => string.Equals(d.Id, MenuTarget.Id, StringComparison.OrdinalIgnoreCase));
        App.Services.Store.SaveStore(store);
        RefreshVisibleEntries();
    }

    [RelayCommand]
    private void RemoveFromLauncher()
    {
        if (MenuTarget is null || App.Services is null)
        {
            return;
        }

        App.Services.Catalog.Remove(MenuTarget.Id);
        ReloadFromCatalog();
    }

    /// <summary>打开别名编辑由 UI 层弹窗处理，这里仅提供设置入口。</summary>
    public event Action<AppEntry>? EditAliasRequested;

    [RelayCommand]
    private void EditAlias()
    {
        if (MenuTarget is not null)
        {
            EditAliasRequested?.Invoke(MenuTarget);
        }
    }

    public void SetAlias(AppEntry entry, string alias)
    {
        entry.Alias = string.IsNullOrWhiteSpace(alias) ? null : alias.Trim();
        entry.DisplayName = string.IsNullOrWhiteSpace(alias)
            ? entry.OriginalName
            : alias.Trim();

        var services = App.Services;
        if (services is not null)
        {
            var store = services.Store.LoadStore();
            if (string.IsNullOrWhiteSpace(alias))
            {
                store.Aliases.Remove(entry.Id.ToLowerInvariant());
            }
            else
            {
                store.Aliases[entry.Id.ToLowerInvariant()] = alias.Trim();
            }
            services.Store.SaveStore(store);
        }

        RefreshVisibleEntries();
    }

    /// <summary>自定义分组（供 UI 的加入/移出分组菜单使用）。</summary>
    public IEnumerable<AppGroup> CustomGroups => Groups.Where(g => !g.IsBuiltIn);

    [RelayCommand]
    private void AddToGroup((string GroupId, string EntryId) payload)
    {
        if (App.Services is null)
        {
            return;
        }

        App.Services.Store.AddToGroup(payload.GroupId, payload.EntryId);
        SyncGroupsFromStore();
        RefreshVisibleEntries();
    }

    [RelayCommand]
    private void RemoveFromGroup((string GroupId, string EntryId) payload)
    {
        if (App.Services is null)
        {
            return;
        }

        App.Services.Store.RemoveFromGroup(payload.GroupId, payload.EntryId);
        SyncGroupsFromStore();
        RefreshVisibleEntries();
    }

    /// <summary>判断某条目是否在某分组内（供 UI 菜单打勾）。</summary>
    public bool IsEntryInGroup(string groupId, string entryId)
    {
        var group = Groups.FirstOrDefault(g => g.Id == groupId);
        return group?.EntryIds.Contains(entryId, StringComparer.OrdinalIgnoreCase) == true;
    }

    #endregion

    #region 分组 CRUD

    public event Action? CreateGroupRequested;
    public event Action<AppGroup>? RenameGroupRequested;
    /// <summary>分组结构/名称变化，UI 据此重建导航。</summary>
    public event Action? GroupsChanged;

    [RelayCommand]
    private void RequestCreateGroup() => CreateGroupRequested?.Invoke();

    public void CreateGroup(string name, string? icon = null)
    {
        if (App.Services is null || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        App.Services.Store.CreateGroup(name.Trim(), icon);
        SyncGroupsFromStore();
        BuildNavItems();
        GroupsChanged?.Invoke();
    }

    [RelayCommand]
    private void RequestRenameGroup(AppGroup group)
    {
        if (!group.IsBuiltIn)
        {
            RenameGroupRequested?.Invoke(group);
        }
    }

    public void RenameGroup(string id, string name, string? icon = null)
    {
        if (App.Services is null || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        App.Services.Store.RenameGroup(id, name.Trim(), icon);
        SyncGroupsFromStore();
        BuildNavItems();
        RefreshVisibleEntries();
        GroupsChanged?.Invoke();
    }

    [RelayCommand]
    private void DeleteGroup(AppGroup group)
    {
        if (App.Services is null || group.IsBuiltIn)
        {
            return;
        }

        App.Services.Store.DeleteGroup(group.Id);
        var nav = NavItems.FirstOrDefault(n => n.Id == group.Id);
        if (nav is not null)
        {
            NavItems.Remove(nav);
        }
        Groups.Remove(group);
        if (SelectedNavId == group.Id)
        {
            SelectedNavId = BuiltInGroups.All;
        }
        GroupsChanged?.Invoke();
    }

    /// <summary>从 store 重新同步内存分组（含内置分组的条目）。</summary>
    private void SyncGroupsFromStore()
    {
        var store = App.Services?.Store.LoadStore();
        if (store is null)
        {
            return;
        }

        Groups.Clear();
        foreach (var g in store.Groups)
        {
            Groups.Add(new AppGroup
            {
                Id = g.Id,
                Name = g.Name,
                IconGlyph = g.Icon,
                IsBuiltIn = g.Id.StartsWith("mountain-", StringComparison.Ordinal),
                EntryIds = g.Paths.ToList()
            });
        }
    }

    #endregion
}
