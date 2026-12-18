using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Mountain.Data;
using Mountain.Models;
using Mountain.Services;

namespace Mountain.ViewModels;

/// <summary>
/// Dock 窗口 ViewModel：从 StoreService 读取真实固定项，随数据变化刷新。
/// </summary>
public partial class DockViewModel : ObservableObject
{
    private readonly AppServices? _services;

    public ObservableCollection<AppEntry> PinnedEntries { get; } = new();

    /// <summary>设置面板中临时编辑的图标大小（滑块绑定），确定后才 SaveAppearance。</summary>
    [ObservableProperty]
    public partial double IconSizeDraft { get; set; } = 44;

    [ObservableProperty]
    public partial double ItemSpacingDraft { get; set; } = 10;

    public void BeginEditAppearance()
    {
        IconSizeDraft = IconSize;
        ItemSpacingDraft = ItemSpacing;
    }

    /// <summary>图标边长（DIP），可在 Dock 设置中调整并持久化。</summary>
    [ObservableProperty]
    public partial int IconSize { get; set; } = 44;

    partial void OnIconSizeChanged(int value)
    {
        foreach (var e in PinnedEntries)
        {
            e.TileSize = value;
        }

        // 启动台按钮里的字形也要跟着缩放（之前固定 FontSize=20，看起来没变化）
        OnPropertyChanged(nameof(LauncherGlyphSize));
        RequestLayoutRefresh();
    }

    /// <summary>启动台按钮字形大小：随图标大小等比缩放。</summary>
    public double LauncherGlyphSize => Math.Round(IconSize * 0.45);

    /// <summary>图标间距（DIP），可在 Dock 设置中调整并持久化。</summary>
    [ObservableProperty]
    public partial int ItemSpacing { get; set; } = 10;

    partial void OnItemSpacingChanged(int value)
    {
        var half = value / 2.0;
        var margin = new Microsoft.UI.Xaml.Thickness(half, 0, half, 0);
        foreach (var e in PinnedEntries)
        {
            e.TileMargin = margin;
        }
        RequestLayoutRefresh();
    }

    /// <summary>Dock 是否使用通透亚克力玻璃背景（false = 纯色背景）。</summary>
    [ObservableProperty]
    public partial bool DockGlass { get; set; } = true;

    partial void OnDockGlassChanged(bool value)
    {
        OnPropertyChanged(nameof(GlassVisibility));
        OnPropertyChanged(nameof(SolidVisibility));
    }

    public Visibility GlassVisibility => DockGlass ? Visibility.Visible : Visibility.Collapsed;

    public Visibility SolidVisibility => DockGlass ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Dock 左侧是否显示时间/日期小组件。</summary>
    [ObservableProperty]
    public partial bool DockShowClock { get; set; } = true;

    partial void OnDockShowClockChanged(bool value)
    {
        OnPropertyChanged(nameof(ClockVisibility));
        RequestLayoutRefresh();
    }

    public Visibility ClockVisibility => DockShowClock ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>外观或尺寸设置变化，UI 据此重算窗口尺寸/重新居中。</summary>
    public event Action? LayoutRefreshRequested;

    private void RequestLayoutRefresh() => LayoutRefreshRequested?.Invoke();

    /// <summary>保存 Dock 外观设置到 store.json。</summary>
    public void SaveAppearance()
    {
        if (_services is null)
        {
            return;
        }

        var store = _services.Store.LoadStore();
        store.Ui.DockIconSize = IconSize;
        store.Ui.DockSpacing = ItemSpacing;
        store.Ui.DockBackdrop = DockGlass ? "Acrylic" : "Solid";
        store.Ui.DockShowClock = DockShowClock;
        _services.Store.SaveStore(store);
    }

    /// <summary>空状态提示的可见性（无固定项时显示）。</summary>
    public Visibility EmptyHintVisibility =>
        PinnedEntries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>分隔线可见性（有固定项时显示）。</summary>
    public Visibility DividerVisibility =>
        PinnedEntries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public event Action? OpenLibraryRequested;
    public event Action<AppEntry>? LaunchRequested;

    public DockViewModel()
    {
        _services = App.Services;
        LoadAppearance();
        Reload();
        App.CatalogChanged += OnDataChanged;
        App.StoreChanged += OnDataChanged;
    }

    private void LoadAppearance()
    {
        var ui = _services?.Store.LoadStore().Ui;
        if (ui is null)
        {
            return;
        }

        // 先设字段再触发刷新，避免构造期事件抖动
        IconSize = ui.DockIconSize > 0 ? ui.DockIconSize : 44;
        ItemSpacing = ui.DockSpacing >= 0 ? ui.DockSpacing : 8;
        DockGlass = !string.Equals(ui.DockBackdrop, "Solid", StringComparison.OrdinalIgnoreCase);
        DockShowClock = ui.DockShowClock;
    }

    private void OnDataChanged()
    {
        var dispatcher = App.DispatcherQueue;
        if (dispatcher is not null)
        {
            dispatcher.TryEnqueue(ReloadAll);
        }
        else
        {
            ReloadAll();
        }
    }

    /// <summary>重新读取外观设置（图标大小/间距）+ 条目。</summary>
    private void ReloadAll()
    {
        LoadAppearance();
        Reload();
    }

    private void Reload()
    {
        PinnedEntries.Clear();
        var store = _services?.Store.LoadStore();
        var catalog = _services?.Catalog.Load();
        if (store is null || catalog is null)
        {
            OnPropertyChanged(nameof(EmptyHintVisibility));
            OnPropertyChanged(nameof(DividerVisibility));
            return;
        }

        // 先解析每个固定项对应的目录应用（规范 Id → 路径/AUMID 兼容旧版 .lnk 路径数据）
        var resolved = new List<(DockItemDto Dock, ScannedAppDto? App)>();
        foreach (var dockItem in store.Dock)
        {
            // 过滤无效项：空标题 / 窗口类名残留（如 "xxxWindowClass 0x..."）
            if (string.IsNullOrWhiteSpace(dockItem.Title) ||
                dockItem.Title.Contains("WindowClass", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            resolved.Add((dockItem, MatchCatalogApp(catalog, dockItem)));
        }

        // 匹配到目录的应用按规范 Id 去重（匹配项优先）；未匹配的旧项按路径/Id 去重，
        // 路径若已被某个匹配项认领则视为重复（迁移前遗留的重复快捷方式固定项）。
        var matchedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, app) in resolved)
        {
            if (app is null)
            {
                continue;
            }
            if (!string.IsNullOrWhiteSpace(app.Id))
            {
                matchedKeys.Add(app.Id.Trim());
            }
            if (!string.IsNullOrWhiteSpace(app.Path))
            {
                matchedKeys.Add(app.Path.Trim());
            }
        }

        var seenAppIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (dockItem, app) in resolved)
        {
            if (app is not null)
            {
                if (!seenAppIds.Add(app.Id))
                {
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(app.Path) && !seenPaths.Add(app.Path.Trim()))
                {
                    continue;
                }
            }
            else
            {
                var rawKey = (!string.IsNullOrWhiteSpace(dockItem.Path) ? dockItem.Path : dockItem.Id).Trim();
                if (rawKey.Length == 0 || matchedKeys.Contains(rawKey) || !seenPaths.Add(rawKey))
                {
                    continue;
                }
            }

            // 匹配到目录时优先用目录里的规范路径 / 图标 token；未匹配时退回固定项自身保存的信息
            var iconSource = app is not null
                ? (!string.IsNullOrEmpty(app.IconKey)
                    ? app.IconKey
                    : !string.IsNullOrEmpty(app.Path) ? app.Path : dockItem.Path)
                : dockItem.Path;
            var aumid = app is not null && !string.IsNullOrEmpty(app.Aumid) ? app.Aumid : dockItem.Aumid;
            var path = app is not null && !string.IsNullOrEmpty(app.Path) ? app.Path : dockItem.Path;

            var entry = new AppEntry
            {
                Id = app is not null && !string.IsNullOrEmpty(app.Id) ? app.Id : dockItem.Id,
                Aumid = aumid,
                Kind = app is not null && Enum.TryParse<AppEntryKind>(app.Kind, out var k)
                    ? k : AppEntryKind.Win32,
                Path = path,
                Arguments = app?.Arguments,
                WorkingDirectory = app?.WorkingDirectory,
                DisplayName = dockItem.Title,
                OriginalName = dockItem.Title,
                IconSourcePath = iconSource,
                IconPath = _services?.Icons.GetCachedPath(iconSource),
                IconGlyph = !string.IsNullOrEmpty(aumid) ? "\uE7F0" : "\uE7C5",
                TileSize = IconSize,
                TileMargin = new Microsoft.UI.Xaml.Thickness(ItemSpacing / 2.0, 0, ItemSpacing / 2.0, 0)
            };
            PinnedEntries.Add(entry);

            // 缓存缺失则异步生成并回填
            if (entry.IconPath is null && !string.IsNullOrEmpty(iconSource) && _services is not null)
            {
                _ = LoadIconAsync(entry, iconSource);
            }
        }

        OnPropertyChanged(nameof(EmptyHintVisibility));
        OnPropertyChanged(nameof(DividerVisibility));
    }

    /// <summary>把一个 Dock 固定项匹配到目录里的规范应用（规范 Id → AUMID → Path → 旧 Id 兜底）。</summary>
    private static ScannedAppDto? MatchCatalogApp(CatalogFile catalog, DockItemDto dockItem)
    {
        var apps = catalog.Apps;

        var match = apps.FirstOrDefault(a =>
            string.Equals(a.Id, dockItem.Id, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            return match;
        }

        if (!string.IsNullOrWhiteSpace(dockItem.Aumid))
        {
            var aumid = dockItem.Aumid.Trim();
            match = apps.FirstOrDefault(a =>
                string.Equals(a.Aumid, aumid, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        if (!string.IsNullOrWhiteSpace(dockItem.Path))
        {
            var path = dockItem.Path.Trim();
            match = apps.FirstOrDefault(a =>
                (!string.IsNullOrEmpty(a.Path) && string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(a.Id, path, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        // 旧版 Dock.Id 可能直接是 exe 路径或 AUMID
        return apps.FirstOrDefault(a =>
            string.Equals(a.Aumid, dockItem.Id, StringComparison.OrdinalIgnoreCase));
    }

    private async Task LoadIconAsync(AppEntry entry, string source)
    {
        if (_services is null)
        {
            return;
        }

        try
        {
            var cached = await _services.Icons.EnsureIconAsync(source);
            if (cached is not null)
            {
                var dispatcher = App.DispatcherQueue;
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
            // 忽略
        }
    }

    [RelayCommand]
    private void OpenLibrary() => OpenLibraryRequested?.Invoke();

    [RelayCommand]
    private void Launch(AppEntry entry) => LaunchRequested?.Invoke(entry);
}
