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
/// 启动台主页面：分组导航、搜索、网格、右键菜单、快捷键。
/// 无常驻详情栏——详情信息走 hover ToolTip，操作走右键菜单。
/// </summary>
public sealed partial class MainPage : Page
{
    public MainViewModel ViewModel { get; } = new();

    public MainPage()
    {
        InitializeComponent();
        PopulateNavigation();

        ViewModel.LaunchRequested += OnLaunchRequested;
        ViewModel.EditAliasRequested += OnEditAliasRequested;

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
        System.Diagnostics.Debug.WriteLine($"[Launch] {entry.DisplayName}");
    }

    #region 右键菜单

    private void AppGridView_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        AppEntry? entry = null;
        if (e.OriginalSource is FrameworkElement element &&
            element.DataContext is AppEntry dataEntry)
        {
            entry = dataEntry;
        }
        else
        {
            // 点在空白处：尝试取选中项
            entry = AppGridView.SelectedItem as AppEntry;
        }

        if (entry is null)
        {
            return;
        }

        ViewModel.MenuTarget = entry;
        var flyout = BuildContextMenu(entry);
        flyout.ShowAt(AppGridView, e.GetPosition(AppGridView));
    }

    private MenuFlyout BuildContextMenu(AppEntry entry)
    {
        var menu = new MenuFlyout();

        menu.Items.Add(new MenuFlyoutItem
        {
            Text = "启动",
            Icon = new FontIcon { Glyph = "\uE768" },
            Command = ViewModel.LaunchCommand,
            CommandParameter = entry
        });

        menu.Items.Add(new MenuFlyoutItem
        {
            Text = "设置别名…",
            Icon = new FontIcon { Glyph = "\uE8AC" },
            Command = ViewModel.EditAliasCommand
        });

        var pinned = App.Services?.Store.LoadStore().Dock
            .Any(d => string.Equals(d.Id, entry.Id, StringComparison.OrdinalIgnoreCase)) == true;
        menu.Items.Add(new MenuFlyoutItem
        {
            Text = pinned ? "从便捷启动移除" : "固定到便捷启动",
            Icon = new FontIcon { Glyph = pinned ? "\uE77A" : "\uE718" },
            Command = pinned ? ViewModel.UnpinFromDockCommand : ViewModel.PinToDockCommand
        });

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem
        {
            Text = "从启动台移除",
            Icon = new FontIcon { Glyph = "\uE711" },
            Command = ViewModel.RemoveFromLauncherCommand
        });

        return menu;
    }

    private async void OnEditAliasRequested(AppEntry entry)
    {
        var dialog = new ContentDialog
        {
            Title = $"设置别名 — {entry.OriginalName}",
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        var box = new TextBox
        {
            Text = entry.Alias ?? string.Empty,
            PlaceholderText = "留空则恢复原名",
            Header = "别名"
        };
        dialog.Content = box;

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.SetAlias(entry, box.Text);
        }
    }

    #endregion

    #region 键盘快捷键

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.K &&
            InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                .HasFlag(CoreVirtualKeyStates.Down))
        {
            SearchBox.Focus(FocusState.Programmatic);
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Escape && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    #endregion
}
