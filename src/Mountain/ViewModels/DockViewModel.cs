using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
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
        Reload();
        App.CatalogChanged += OnDataChanged;
        App.StoreChanged += OnDataChanged;
    }

    private void OnDataChanged()
    {
        var dispatcher = App.DispatcherQueue;
        if (dispatcher is not null)
        {
            dispatcher.TryEnqueue(Reload);
        }
        else
        {
            Reload();
        }
    }

    private void Reload()
    {
        PinnedEntries.Clear();
        var store = _services?.Store.LoadStore();
        var catalog = _services?.Catalog.Load();
        if (store is null || catalog is null)
        {
            return;
        }

        foreach (var dockItem in store.Dock)
        {
            var app = catalog.Apps.FirstOrDefault(a =>
                string.Equals(a.Id, dockItem.Id, StringComparison.OrdinalIgnoreCase));
            var iconSource = app?.IconKey ?? dockItem.Path;

            var entry = new AppEntry
            {
                Id = dockItem.Id,
                Aumid = dockItem.Aumid ?? app?.Aumid,
                Kind = app is not null && Enum.TryParse<AppEntryKind>(app.Kind, out var k)
                    ? k : AppEntryKind.Win32,
                Path = dockItem.Path ?? app?.Path,
                DisplayName = dockItem.Title,
                OriginalName = dockItem.Title,
                IconSourcePath = iconSource,
                IconPath = _services?.Icons.GetCachedPath(iconSource),
                IconGlyph = app?.Aumid is not null ? "\uE7F0" : "\uE7C5"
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
