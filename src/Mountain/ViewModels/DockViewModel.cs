using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mountain.Data;
using Mountain.Models;

namespace Mountain.ViewModels;

/// <summary>
/// Dock 窗口 ViewModel：固定项磁贴 + 打开启动台/托盘动作。
/// UI 阶段用 SampleData 的便捷启动项，后端阶段接入 StoreService。
/// </summary>
public partial class DockViewModel : ObservableObject
{
    public ObservableCollection<AppEntry> PinnedEntries { get; } = new();

    /// <summary>请求打开启动台。</summary>
    public event Action? OpenLibraryRequested;

    /// <summary>请求启动应用。</summary>
    public event Action<AppEntry>? LaunchRequested;

    public DockViewModel()
    {
        var pinned = SampleData.CreateGroups()
            .First(g => g.Id == BuiltInGroups.Pinned);
        var all = SampleData.CreateEntries();
        foreach (var id in pinned.EntryIds)
        {
            var entry = all.FirstOrDefault(e => e.Id == id);
            if (entry is not null)
            {
                PinnedEntries.Add(entry);
            }
        }
    }

    [RelayCommand]
    private void OpenLibrary() => OpenLibraryRequested?.Invoke();

    [RelayCommand]
    private void Launch(AppEntry entry) => LaunchRequested?.Invoke(entry);
}
