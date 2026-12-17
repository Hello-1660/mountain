using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Mountain.Models;
using Mountain.ViewModels;
using Windows.System;
using Windows.UI.Core;

namespace Mountain;

/// <summary>
/// 启动台主页面。UI 阶段的事件处理与快捷键；启动动作通过 ViewModel.LaunchRequested 事件暴露，
/// 后端阶段由 LaunchService 订阅。
/// </summary>
public sealed partial class MainPage : Page
{
    public MainViewModel ViewModel { get; } = new();

    public MainPage()
    {
        InitializeComponent();
        PopulateNavigation();

        // 后端阶段：订阅启动请求（此处仅占位，真实启动在 LaunchService 接入后实现）
        ViewModel.LaunchRequested += OnLaunchRequested;

        Loaded += MainPage_Loaded;
    }

    private void MainPage_Loaded(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void PopulateNavigation()
    {
        foreach (var nav in ViewModel.NavItems)
        {
            var item = new NavigationViewItem
            {
                Tag = nav.Id,
                Content = nav.Label,
                Icon = new FontIcon { Glyph = nav.Glyph },
                IsSelected = nav.IsSelected
            };
            RootNavigation.MenuItems.Add(item);
        }
    }

    private void NavigationView_SelectionChanged(NavigationView sender,
        NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item && item.Tag is string id)
        {
            ViewModel.SelectedNavId = id;
        }
    }

    private void AppGridView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ViewModel.SelectedEntry = AppGridView.SelectedItem as AppEntry;
    }

    private void AppGridView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AppEntry entry)
        {
            ViewModel.LaunchCommand.Execute(entry);
        }
    }

    private void PinnedTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is AppEntry entry)
        {
            ViewModel.LaunchCommand.Execute(entry);
        }
    }

    private void OnLaunchRequested(AppEntry entry)
    {
        // UI 阶段仅记录，避免静默无反馈；后端阶段替换为 LaunchService.Launch(entry)
        System.Diagnostics.Debug.WriteLine($"[Launch requested] {entry.DisplayName} ({entry.Kind})");
    }

    #region 键盘快捷键

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        // Ctrl+K 聚焦搜索
        if (e.Key == VirtualKey.K &&
            InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                .HasFlag(CoreVirtualKeyStates.Down))
        {
            SearchBox.Focus(FocusState.Programmatic);
            e.Handled = true;
            return;
        }

        // Esc：清空搜索 / 取消选择
        if (e.Key == VirtualKey.Escape)
        {
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Text = string.Empty;
            }
            else if (ViewModel.SelectedEntry is not null)
            {
                AppGridView.SelectedItem = null;
                ViewModel.SelectedEntry = null;
            }
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    #endregion
}
