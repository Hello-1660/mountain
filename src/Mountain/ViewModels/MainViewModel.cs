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
    /// <summary>全部应用（扫描目录 / 示例数据）。扫描完成后可整体替换。</summary>
    private List<AppEntry> _allEntries = new();

    /// <summary>分组定义。</summary>
    public ObservableCollection<AppGroup> Groups { get; } = new();

    /// <summary>当前分组显示的应用（搜索/分组过滤后的结果）。保持同一集合实例并原地增删。</summary>
    public ObservableCollection<AppEntry> VisibleEntries { get; } = new();

    /// <summary>顶部标题：当前分组名；搜索时显示“xx 的搜索结果”。</summary>
    [ObservableProperty]
    public partial string HeaderTitle { get; set; } = "全部应用";

    /// <summary>顶部副标题：当前可见应用数量（搜索时是命中数）。</summary>
    [ObservableProperty]
    public partial string HeaderSubtitle { get; set; } = string.Empty;

    /// <summary>导航项（内置 + 自定义分组），含显示名与字形图标。</summary>
    public ObservableCollection<NavItem> NavItems { get; } = new();

    public MainViewModel()
    {
        var services = App.Services;

        // 先建立分组与导航（默认选中“全部应用”），再加载目录与别名
        foreach (var g in LoadGroups(services))
        {
            Groups.Add(g);
        }

        BuildNavItems();
        SelectedNavId = BuiltInGroups.All;

        ReloadFromCatalog(reloadGroups: false);

        // 扫描完成后刷新数据（首次扫描/目录变化/存储迁移）
        App.CatalogChanged += OnCatalogChanged;

        // 设置项：是否双击启动（存储变化时同步）
        LaunchOnDoubleClick = services?.Store.LoadStore().Ui.LaunchOnDoubleClick == true;
        App.StoreChanged += OnStoreSettingsChanged;
    }

    /// <summary>
    /// 启动台窗口真关闭时退订 App 的全局事件，避免旧的 MainViewModel / MainPage 被静态事件引用而泄漏。
    /// </summary>
    public void DetachFromAppEvents()
    {
        App.CatalogChanged -= OnCatalogChanged;
        App.StoreChanged -= OnStoreSettingsChanged;
    }

    /// <summary>是否双击启动应用（默认单击启动）。</summary>
    public bool LaunchOnDoubleClick { get; private set; }

    private void OnStoreSettingsChanged()
    {
        LaunchOnDoubleClick = App.Services?.Store.LoadStore().Ui.LaunchOnDoubleClick == true;
    }

    /// <summary>
    /// 从目录重建应用列表并刷新视图：套用 store 别名、同步已缓存图标、刷新当前分组并异步加载图标。
    /// <paramref name="reloadGroups"/> 为 true 时同时从 store 重载分组/导航（目录刷新、迁移、恢复后调用）。
    /// </summary>
    private void ReloadFromCatalog(bool reloadGroups)
    {
        var services = App.Services;
        var catalog = services?.Catalog.Load();
        var aliases = LoadAliases(services?.Store.LoadStore());

        // 有真实目录数据就使用它：即使 Apps 为空（全部应用都被移除）也不能回退到示例数据，
        // 否则“全部移除”后会重新冒出示例应用。仅在没有后端服务的预览场景才用 SampleData。
        _allEntries = services is not null && catalog is not null
            ? (catalog.Apps ?? new List<ScannedAppDto>())
                .Select(dto => ToAppEntry(dto, aliases)).ToList()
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

        if (reloadGroups)
        {
            ReloadGroupsFromStore();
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
        // 扫描/刷新可能迁移了 store 里的 Dock/Groups/Aliases：条目、分组、导航、别名必须一起重载
        ReloadFromCatalog(reloadGroups: true);
    }

    /// <summary>外部修改 catalog（如从“已移除的应用”恢复条目）后刷新视图。</summary>
    public void RefreshFromCatalog() => ReloadFromCatalog(reloadGroups: true);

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

    /// <summary>读取 store 别名表（键为小写 Id）；大小写不敏感以兼容旧数据里的混合大小写键。</summary>
    private static Dictionary<string, string> LoadAliases(StoreFile? store)
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (store is null)
        {
            return aliases;
        }

        foreach (var (key, value) in store.Aliases)
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value))
            {
                continue;
            }
            aliases[key.Trim()] = value.Trim();
        }
        return aliases;
    }

    /// <summary>从持久化 DTO 转换为 UI 实体，并套用 store 里持久化的用户别名。</summary>
    private static AppEntry ToAppEntry(ScannedAppDto dto, IReadOnlyDictionary<string, string> aliases)
    {
        var kind = Enum.TryParse<AppEntryKind>(dto.Kind, out var k) ? k : AppEntryKind.Win32;
        var entry = new AppEntry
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

        // 别名键为小写 Id（字典大小写不敏感）；没有别名时保留扫描名/用户已设置的状态
        if (!string.IsNullOrEmpty(dto.Id) && aliases.TryGetValue(dto.Id, out var alias))
        {
            entry.Alias = alias;
            entry.DisplayName = alias;
        }

        return entry;
    }

    /// <summary>读取用户分组：有 store 就按 store（无自定义分组即空），无后端服务时才回退示例分组。</summary>
    private static List<AppGroup> LoadGroups(AppServices? services)
    {
        var store = services?.Store.LoadStore();
        if (store is null)
        {
            return SampleData.CreateGroups();
        }

        return store.Groups.Select(g => new AppGroup
        {
            Id = g.Id,
            Name = g.Name,
            IconGlyph = g.Icon,
            IsBuiltIn = g.Id.StartsWith("mountain-", StringComparison.Ordinal),
            EntryIds = g.Paths.ToList()
        }).ToList();
    }

    /// <summary>
    /// 从 store 重新加载分组并刷新导航：保留仍有效的当前选择；仅当导航结构/标题/图标确实变化时
    /// 才通知 UI 清空重建（避免每次目录刷新导致选中项闪烁、丢失或重复导航项）。
    /// </summary>
    private void ReloadGroupsFromStore()
    {
        var oldSignature = NavSignature(NavItems);

        Groups.Clear();
        foreach (var g in LoadGroups(App.Services))
        {
            Groups.Add(g);
        }

        // 当前选中的自定义分组已不存在（被删除/被迁移合并）时回退“全部应用”
        var selectionReset = false;
        if (SelectedNavId != BuiltInGroups.All &&
            !Groups.Any(g => !g.IsBuiltIn && string.Equals(g.Id, SelectedNavId, StringComparison.Ordinal)))
        {
            SelectedNavId = BuiltInGroups.All;
            selectionReset = true;
        }

        BuildNavItems();

        if (selectionReset ||
            !string.Equals(oldSignature, NavSignature(NavItems), StringComparison.Ordinal))
        {
            GroupsChanged?.Invoke();
        }
    }

    /// <summary>导航项签名（Id + 显示名 + 图标），用于判断是否需要让 UI 重建导航。</summary>
    private static string NavSignature(IEnumerable<NavItem> items) =>
        string.Join("\u001f", items.Select(i => string.Concat(i.Id, "\u001e", i.Label, "\u001e", i.Glyph)));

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

        // 原地同步集合：整体替换集合实例会让 GridView 丢弃整批已实现的项容器并触发全量重建；
        // 搜索时逐字重建既拖慢输入，也会放大 WinUI 原生资源的滞留。
        var target = source.ToList();
        SyncVisibleEntries(target);
        var visibleCount = target.Count;

        // 顶部标题区：标题跟随分组/搜索词，副标题显示当前数量
        var groupLabel = NavItems.FirstOrDefault(n => n.Id == SelectedNavId)?.Label ?? "全部应用";
        if (query.Length > 0)
        {
            HeaderTitle = $"“{query}”的搜索结果";
            HeaderSubtitle = $"找到 {visibleCount} 个应用";
        }
        else
        {
            HeaderTitle = groupLabel;
            HeaderSubtitle = $"共 {visibleCount} 个应用";
        }
    }

    private void SyncVisibleEntries(List<AppEntry> target)
    {
        var desired = new HashSet<AppEntry>(target);
        for (var i = VisibleEntries.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(VisibleEntries[i]))
            {
                VisibleEntries.RemoveAt(i);
            }
        }

        for (var i = 0; i < target.Count; i++)
        {
            if (i < VisibleEntries.Count && ReferenceEquals(VisibleEntries[i], target[i]))
            {
                continue;
            }

            var existing = VisibleEntries.IndexOf(target[i]);
            if (existing >= 0)
            {
                VisibleEntries.Move(existing, i);
            }
            else
            {
                VisibleEntries.Insert(i, target[i]);
            }
        }

        while (VisibleEntries.Count > target.Count)
        {
            VisibleEntries.RemoveAt(VisibleEntries.Count - 1);
        }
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

    #region 启动

    /// <summary>
    /// 启动应用：统一走 <see cref="App.LaunchAppAsync"/>，
    /// 由全局 LaunchStarting / LaunchCompleted 事件驱动启动提示（正在启动 / 已启动 / 启动失败）。
    /// </summary>
    [RelayCommand]
    private async Task LaunchAsync(AppEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        var ok = await App.LaunchAppAsync(entry);

        // 设置「启动应用后关闭启动台」：仅从启动台启动成功时关闭；Dock 启动不经过这里。
        if (ok && App.Services?.Store.LoadStore().Ui.CloseLauncherAfterLaunch == true)
        {
            App.CloseLibrary();
        }
    }

    #endregion

    #region 右键菜单（替代常驻详情面板）

    /// <summary>当前右键菜单目标项。</summary>
    [ObservableProperty]
    public partial AppEntry? MenuTarget { get; set; }

    /// <summary>
    /// 固定项是否对应当前应用：规范 Id、启动路径或 AUMID 任一命中即视为同一应用。
    /// 兼容旧版 store（Dock.Id 是 .lnk 路径、与目录规范 Id 不一致）以及重复固定项。
    /// </summary>
    private static bool MatchesDockItem(DockItemDto dock, AppEntry entry)
    {
        if (string.Equals(dock.Id, entry.Id, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 旧数据里 Dock.Id/Path 与目录规范 Id/Path 可能互换（lnk 路径 / exe 路径），两个方向都匹配
        if (!string.IsNullOrEmpty(dock.Id) && !string.IsNullOrEmpty(entry.Path) &&
            string.Equals(dock.Id, entry.Path, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(dock.Path) && !string.IsNullOrEmpty(entry.Id) &&
            string.Equals(dock.Path, entry.Id, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(dock.Path) && !string.IsNullOrEmpty(entry.Path) &&
            string.Equals(dock.Path, entry.Path, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(dock.Aumid) &&
            (string.Equals(dock.Aumid, entry.Id, StringComparison.OrdinalIgnoreCase) ||
             (!string.IsNullOrEmpty(entry.Aumid) &&
              string.Equals(dock.Aumid, entry.Aumid, StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }

        return false;
    }

    /// <summary>供 UI（右键菜单文案/固定状态）判断某应用是否已固定到 Dock。</summary>
    public bool IsPinnedToDock(AppEntry entry)
    {
        var store = App.Services?.Store.LoadStore();
        return store?.Dock.Any(d => MatchesDockItem(d, entry)) == true;
    }

    [RelayCommand]
    private void PinToDock()
    {
        if (MenuTarget is null || App.Services is null)
        {
            return;
        }

        var store = App.Services.Store.LoadStore();
        // 同一应用可能以不同 id（桌面 lnk / exe）或旧版重复项存在：按 id/path/aumid 任一命中都视为已固定
        if (store.Dock.Any(d => MatchesDockItem(d, MenuTarget)))
        {
            return;
        }

        store.Dock.Add(new DockItemDto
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
        // 迁移前的旧数据可能同时存在 id 命中与 path 命中的重复固定项，全部移除
        var removed = store.Dock.RemoveAll(d => MatchesDockItem(d, MenuTarget));
        if (removed > 0)
        {
            App.Services.Store.SaveStore(store);
        }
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
        // 通知其它界面（Dock/打开中的“已移除的应用”对话框等）目录已变化，再立即刷新启动台
        App.NotifyCatalogChanged();
        ReloadFromCatalog(reloadGroups: false);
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
        var normalized = string.IsNullOrWhiteSpace(alias) ? null : alias.Trim();
        entry.Alias = normalized;
        entry.DisplayName = normalized ?? entry.OriginalName;

        var services = App.Services;
        if (services is not null)
        {
            var store = services.Store.LoadStore();
            var key = entry.Id.Trim().ToLowerInvariant();

            // 清掉同一 Id 的大小写变体旧键，统一以小写 Id 重新写入，避免 reload 后出现两个别名
            foreach (var existingKey in store.Aliases.Keys
                         .Where(k => string.Equals(k.Trim(), key, StringComparison.OrdinalIgnoreCase))
                         .ToList())
            {
                store.Aliases.Remove(existingKey);
            }

            if (normalized is not null)
            {
                store.Aliases[key] = normalized;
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
        if (App.Services is null)
        {
            return;
        }

        Groups.Clear();
        foreach (var g in LoadGroups(App.Services))
        {
            Groups.Add(g);
        }
    }

    #endregion
}
