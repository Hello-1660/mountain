using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mountain.Data;
using Mountain.Models;
using Mountain.ViewModels;
using Windows.System;
using Windows.UI;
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

    /// <summary>重建导航期间忽略 NavigationView 因清空/添加项产生的瞬时 SelectionChanged。</summary>
    private bool _rebuildingNavigation;

    private void RebuildNavigationItems()
    {
        _rebuildingNavigation = true;
        try
        {
            var selectedId = ViewModel.SelectedNavId;
            RootNavigation.MenuItems.Clear();
            NavigationViewItem? selectedItem = null;
            foreach (var nav in ViewModel.NavItems)
            {
                var item = new NavigationViewItem
                {
                    Tag = nav.Id,
                    Content = nav.Label,
                    Icon = new FontIcon { Glyph = nav.Glyph },
                    IsSelected = nav.Id == selectedId
                };

                // 自定义分组：右键重命名/删除
                var group = ViewModel.Groups.FirstOrDefault(g => g.Id == nav.Id && !g.IsBuiltIn);
                if (group is not null)
                {
                    var groupMenu = new MenuFlyout();
                    groupMenu.Items.Add(new MenuFlyoutItem
                    {
                        Text = "编辑分组…",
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
                if (nav.Id == selectedId)
                {
                    selectedItem = item;
                }
            }

            // 清空重建后显式恢复当前选中项，避免迁移/刷新分组后导航失去选中态
            if (selectedItem is not null)
            {
                RootNavigation.SelectedItem = selectedItem;
                selectedItem.IsSelected = true;
            }
        }
        finally
        {
            _rebuildingNavigation = false;
        }
    }

    private void NavigationView_SelectionChanged(NavigationView sender,
        NavigationViewSelectionChangedEventArgs args)
    {
        if (_rebuildingNavigation)
        {
            return;
        }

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

        var pinned = ViewModel.IsPinnedToDock(entry);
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

    /// <summary>查看已从启动台移除的应用，支持一键重新添加回启动台。</summary>
    private async void RemovedAppsNavItem_Tapped(object sender, TappedRoutedEventArgs e)
    {
        var catalog = App.Services?.Catalog;
        if (catalog is null)
        {
            return;
        }

        var listPanel = new StackPanel { Spacing = 8 };
        var scroll = new ScrollViewer
        {
            Content = listPanel,
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var statusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        var busy = false;
        string? restoringId = null;

        static string GetDisplayName(ScannedAppDto app)
        {
            if (!string.IsNullOrWhiteSpace(app.Name) &&
                !string.Equals(app.Name, app.Id, StringComparison.OrdinalIgnoreCase))
            {
                return app.Name;
            }

            // 旧版黑名单可能只存了 id（exe/lnk 路径）：目录迁移未命中时退化显示可读文件名
            try
            {
                var fileName = Path.GetFileNameWithoutExtension(
                    !string.IsNullOrWhiteSpace(app.Path) ? app.Path : app.Id);
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    return fileName;
                }
            }
            catch
            {
                // 非法路径字符：退回原 id
            }
            return app.Id;
        }

        void SetStatus(string? message, bool isError = false)
        {
            if (string.IsNullOrEmpty(message))
            {
                statusText.Text = string.Empty;
                statusText.Visibility = Visibility.Collapsed;
                return;
            }

            statusText.Text = message;
            statusText.Visibility = Visibility.Visible;
            statusText.Foreground = new SolidColorBrush(isError
                ? Color.FromArgb(255, 196, 43, 28)
                : Color.FromArgb(255, 15, 123, 15));
        }

        void Rebuild()
        {
            listPanel.Children.Clear();
            var removed = catalog.GetRemovedApps();
            if (removed.Count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = "没有已移除的应用。在启动台右键选择“从启动台移除”的应用会列在这里。",
                    Opacity = 0.65,
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            foreach (var app in removed)
            {
                var id = app.Id;
                var displayName = GetDisplayName(app);

                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = displayName,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 320
                });
                if (!string.IsNullOrEmpty(app.Path))
                {
                    info.Children.Add(new TextBlock
                    {
                        Text = app.Path,
                        FontSize = 11,
                        Opacity = 0.55,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 320
                    });
                }
                Grid.SetColumn(info, 0);
                row.Children.Add(info);

                var restoreButton = new Button
                {
                    Content = string.Equals(id, restoringId, StringComparison.OrdinalIgnoreCase)
                        ? "正在重新添加…"
                        : "重新添加",
                    IsEnabled = !busy,
                    VerticalAlignment = VerticalAlignment.Center
                };
                restoreButton.Click += async (_, _) =>
                {
                    if (busy)
                    {
                        return;
                    }

                    // Restore 会重新扫描目录（同步、可能耗时），放到后台线程并禁用按钮防重复点击
                    busy = true;
                    restoringId = id;
                    SetStatus($"正在重新添加“{displayName}”…");
                    Rebuild();

                    bool restored;
                    try
                    {
                        restored = await Task.Run(() => catalog.Restore(id));
                    }
                    catch (Exception ex)
                    {
                        restored = false;
                        System.Diagnostics.Debug.WriteLine($"[RemovedApps] Restore({id}) 失败: {ex}");
                    }
                    finally
                    {
                        busy = false;
                        restoringId = null;
                    }

                    if (restored)
                    {
                        // 先通知全局（Dock/其它 ViewModel）目录已变化，再立即刷新启动台
                        App.NotifyCatalogChanged();
                        ViewModel.RefreshFromCatalog();
                        SetStatus($"已将“{displayName}”重新添加到启动台。");
                    }
                    else
                    {
                        SetStatus($"重新添加“{displayName}”失败：未找到可用的启动目标，请确认应用仍已安装后重试。",
                            isError: true);
                    }

                    Rebuild();
                };
                Grid.SetColumn(restoreButton, 1);
                row.Children.Add(restoreButton);

                listPanel.Children.Add(row);
            }
        }

        Rebuild();

        var content = new StackPanel { Spacing = 10, MinWidth = 420 };
        content.Children.Add(new TextBlock
        {
            Text = "从启动台移除的应用会列在这里，点“重新添加”即可恢复。",
            FontSize = 12,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(scroll);
        content.Children.Add(statusText);

        var dialog = new ContentDialog
        {
            Title = "已移除的应用",
            Content = content,
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        // 对话框打开期间若目录被后台扫描/迁移更新（例如旧黑名单补全了应用名），实时重建行
        void OnCatalogChangedWhileOpen() => Rebuild();
        App.CatalogChanged += OnCatalogChangedWhileOpen;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            App.CatalogChanged -= OnCatalogChangedWhileOpen;
        }
    }

    /// <summary>可选分组图标（Segoe Fluent Icons 字形 + 中文名）。</summary>
    private static readonly (string Glyph, string Label)[] GroupIconChoices =
    {
        ("\uE8B7", "文件夹"),
        ("\uE734", "星标"),
        ("\uE774", "地球"),
        ("\uE8A5", "文档"),
        ("\uE7FC", "游戏"),
        ("\uE713", "工具"),
        ("\uE8D6", "音乐"),
        ("\uE7B8", "集合"),
        ("\uE71D", "应用"),
        ("\uE8FD", "列表"),
        ("\uE80F", "主页"),
        ("\uE7C3", "页面"),
    };

    /// <summary>构建"分组图标"下拉选择器（每项字形 + 名称）。</summary>
    private static ComboBox CreateGroupIconPicker(string? selectedGlyph)
    {
        var combo = new ComboBox { Header = "分组图标", HorizontalAlignment = HorizontalAlignment.Stretch };
        var selectedIndex = 0;
        for (var i = 0; i < GroupIconChoices.Length; i++)
        {
            var (glyph, label) = GroupIconChoices[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            combo.Items.Add(row);
            if (!string.IsNullOrEmpty(selectedGlyph) && selectedGlyph == glyph)
            {
                selectedIndex = i;
            }
        }
        combo.SelectedIndex = selectedIndex;
        return combo;
    }

    private static string GetPickedGroupGlyph(ComboBox combo)
    {
        var i = combo.SelectedIndex;
        return i >= 0 && i < GroupIconChoices.Length ? GroupIconChoices[i].Glyph : GroupIconChoices[0].Glyph;
    }

    private async void OnCreateGroupRequested()
    {
        var box = new TextBox { PlaceholderText = "分组名称", Header = "分组名称" };
        var iconPicker = CreateGroupIconPicker(null);
        var panel = new StackPanel { Spacing = 12, MinWidth = 280 };
        panel.Children.Add(box);
        panel.Children.Add(iconPicker);

        var dialog = new ContentDialog
        {
            Title = "新建分组",
            PrimaryButtonText = "创建",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = panel,
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
        {
            ViewModel.CreateGroup(box.Text, GetPickedGroupGlyph(iconPicker));
        }
    }

    private async void OnRenameGroupRequested(Models.AppGroup group)
    {
        var box = new TextBox { Text = group.Name, Header = "分组名称" };
        var currentGlyph = group.IconGlyph
            ?? ViewModel.NavItems.FirstOrDefault(n => n.Id == group.Id)?.Glyph;
        var iconPicker = CreateGroupIconPicker(currentGlyph);
        var panel = new StackPanel { Spacing = 12, MinWidth = 280 };
        panel.Children.Add(box);
        panel.Children.Add(iconPicker);

        var dialog = new ContentDialog
        {
            Title = "编辑分组",
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = panel,
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
        {
            ViewModel.RenameGroup(group.Id, box.Text, GetPickedGroupGlyph(iconPicker));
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
