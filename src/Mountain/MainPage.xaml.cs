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
        ViewModel.CreateGroupRequested += OnCreateGroupRequested;
        ViewModel.RenameGroupRequested += OnRenameGroupRequested;
        ViewModel.GroupsChanged += RebuildNavigationItems;

        Loaded += MainPage_Loaded;
    }

    private void MainPage_Loaded(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void PopulateNavigation()
    {
        RebuildNavigationItems();
    }

    private void RebuildNavigationItems()
    {
        RootNavigation.MenuItems.Clear();
        foreach (var nav in ViewModel.NavItems)
        {
            var item = new NavigationViewItem
            {
                Tag = nav.Id,
                Content = nav.Label,
                Icon = new FontIcon { Glyph = nav.Glyph },
                IsSelected = nav.IsSelected
            };

            // 自定义分组：右键重命名/删除
            var group = ViewModel.Groups.FirstOrDefault(g => g.Id == nav.Id && !g.IsBuiltIn);
            if (group is not null)
            {
                var groupMenu = new MenuFlyout();
                groupMenu.Items.Add(new MenuFlyoutItem
                {
                    Text = "重命名",
                    Icon = new FontIcon { Glyph = "\uE8AC" },
                    Command = ViewModel.RequestRenameGroupCommand,
                    CommandParameter = group
                });
                groupMenu.Items.Add(new MenuFlyoutItem
                {
                    Text = "删除分组",
                    Icon = new FontIcon { Glyph = "\uE711" },
                    Command = ViewModel.DeleteGroupCommand,
                    CommandParameter = group
                });
                item.ContextFlyout = groupMenu;
            }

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
        // 双击启动模式：单击只选中，不启动
        if (ViewModel.LaunchOnDoubleClick)
        {
            return;
        }

        if (e.ClickedItem is AppEntry entry)
        {
            ViewModel.LaunchCommand.Execute(entry);
        }
    }

    private void AppGridView_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!ViewModel.LaunchOnDoubleClick)
        {
            return;
        }

        AppEntry? entry = null;
        if (e.OriginalSource is FrameworkElement fe && fe.DataContext is AppEntry de)
        {
            entry = de;
        }
        entry ??= AppGridView.SelectedItem as AppEntry;

        if (entry is not null)
        {
            ViewModel.LaunchCommand.Execute(entry);
        }
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        await SettingsDialog.ShowAsync(XamlRoot);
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
            Text = pinned ? "从 Dock 栏移除" : "固定到 Dock 栏",
            Icon = new FontIcon { Glyph = pinned ? "\uE77A" : "\uE718" },
            Command = pinned ? ViewModel.UnpinFromDockCommand : ViewModel.PinToDockCommand
        });

        // 加入分组：自定义分组子菜单，已加入的打勾（点击可移出）
        var customGroups = ViewModel.CustomGroups.ToList();
        if (customGroups.Count > 0)
        {
            var groupSub = new MenuFlyoutSubItem
            {
                Text = "分组",
                Icon = new FontIcon { Glyph = "\uE7B8" }
            };
            foreach (var group in customGroups)
            {
                var inGroup = ViewModel.IsEntryInGroup(group.Id, entry.Id);
                var item = new MenuFlyoutItem
                {
                    Text = group.Name,
                    Command = inGroup
                        ? ViewModel.RemoveFromGroupCommand
                        : ViewModel.AddToGroupCommand,
                    CommandParameter = (group.Id, entry.Id)
                };
                if (inGroup)
                {
                    item.Icon = new FontIcon { Glyph = "\uE73E" }; // 勾
                }
                groupSub.Items.Add(item);
            }
            menu.Items.Add(groupSub);
        }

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

    #region 分组管理

    private void AddGroupNavItem_Tapped(object sender, TappedRoutedEventArgs e)
    {
        ViewModel.RequestCreateGroupCommand.Execute(null);
    }

    private async void OnCreateGroupRequested()
    {
        var box = new TextBox { PlaceholderText = "分组名称", Header = "新建分组" };
        var dialog = new ContentDialog
        {
            Title = "新建分组",
            PrimaryButtonText = "创建",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = box,
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
        {
            ViewModel.CreateGroup(box.Text);
        }
    }

    private async void OnRenameGroupRequested(Models.AppGroup group)
    {
        var box = new TextBox { Text = group.Name, Header = "分组名称" };
        var dialog = new ContentDialog
        {
            Title = "重命名分组",
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = box,
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
        {
            ViewModel.RenameGroup(group.Id, box.Text);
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
