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
        _sidebarPaneCallbackToken = RootNavigation.RegisterPropertyChangedCallback(
            NavigationView.IsPaneOpenProperty, OnNavigationPaneOpenChanged);

        ViewModel.EditAliasRequested += OnEditAliasRequested;
        ViewModel.CreateGroupRequested += OnCreateGroupRequested;
        ViewModel.RenameGroupRequested += OnRenameGroupRequested;
        ViewModel.GroupsChanged += RebuildNavigationItems;

        // 所有入口（启动台 / Dock）的启动都会经 App.LaunchAppAsync 触发这两个事件，
        // 这里显示“正在启动 → 已启动 / 启动失败”的 InfoBar 提示。
        App.LaunchStarting += OnLaunchStarting;
        App.LaunchCompleted += OnLaunchCompleted;

        Loaded += MainPage_Loaded;
    }

    /// <summary>启动台窗口真关闭时退订静态事件（窗口复用期间不会走到，只有 App 退出才会）。</summary>
    public void DetachFromAppEvents()
    {
        ViewModel.DetachFromAppEvents();
        App.LaunchStarting -= OnLaunchStarting;
        App.LaunchCompleted -= OnLaunchCompleted;
        if (_sidebarPaneCallbackToken != 0)
        {
            RootNavigation.UnregisterPropertyChangedCallback(
                NavigationView.IsPaneOpenProperty, _sidebarPaneCallbackToken);
            _sidebarPaneCallbackToken = 0;
        }
        _launchInfoTimer?.Stop();
        SettingsPane.Detach();
    }

    // ===== 侧边栏缩起状态持久化 =====

    private bool _applyingSidebarState;
    private bool _sidebarStateRestored;
    private long _sidebarPaneCallbackToken;

    /// <summary>启动时按 store.ui.sidebarCollapsed 恢复 NavigationView 的缩起/展开状态。</summary>
    private void ApplySavedSidebarState()
    {
        try
        {
            var collapsed = App.Services?.Store.LoadStore().Ui.SidebarCollapsed == true;
            _applyingSidebarState = true;
            RootNavigation.IsPaneOpen = !collapsed;
        }
        catch
        {
            // store 不可用时保持 NavigationView 默认展开
        }
        finally
        {
            _applyingSidebarState = false;
        }
    }

    /// <summary>用户点汉堡按钮折叠/展开侧边栏时写回 store（初值恢复期间不写）。</summary>
    private void OnNavigationPaneOpenChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (_applyingSidebarState || !_sidebarStateRestored)
        {
            return;
        }

        try
        {
            var services = App.Services;
            if (services is null)
            {
                return;
            }

            var collapsed = !RootNavigation.IsPaneOpen;
            var store = services.Store.LoadStore();
            if (store.Ui.SidebarCollapsed == collapsed)
            {
                return;
            }

            store.Ui.SidebarCollapsed = collapsed;
            services.Store.SaveStore(store);
        }
        catch
        {
            // 保存失败不影响侧边栏交互
        }
    }

    // ===== 设置页（与应用列表同窗口、右侧直接显示） =====

    private bool _isSettingsOpen;
    /// <summary>重建导航期间忽略 NavigationView 因清空/添加项产生的瞬时 SelectionChanged。</summary>
    private bool _rebuildingNavigation;

    /// <summary>打开设置：null 显示设置首页，否则直接进入对应分类（如 "dock"）。</summary>
    public void OpenSettings(string? category = null)
    {
        _isSettingsOpen = true;
        LibraryView.Visibility = Visibility.Collapsed;
        SettingsPane.Visibility = Visibility.Visible;

        if (RootNavigation.SettingsItem is NavigationViewItem settingsItem)
        {
            RootNavigation.SelectedItem = settingsItem;
        }

        HideLaunchInfo();
        SettingsPane.Activate(category);
    }

    /// <summary>收起设置页、恢复应用列表（不改左侧导航选中项）。</summary>
    private void CloseSettingsPane()
    {
        if (!_isSettingsOpen)
        {
            return;
        }

        _isSettingsOpen = false;
        SettingsPane.Deactivate();
        SettingsPane.Visibility = Visibility.Collapsed;
        LibraryView.Visibility = Visibility.Visible;
    }

    /// <summary>Esc 回到应用列表：收起设置页并把左侧导航选回当前分组。</summary>
    private void ExitSettingsToLibrary()
    {
        CloseSettingsPane();

        var nav = RootNavigation.MenuItems.OfType<NavigationViewItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, ViewModel.SelectedNavId, StringComparison.Ordinal));
        if (nav is not null)
        {
            RootNavigation.SelectedItem = nav;
            nav.IsSelected = true;
        }
    }

    /// <summary>窗口即将隐藏：先落盘设置页里尚未保存的滑杆等编辑（原 ContentDialog 的 finally 语义）。</summary>
    public void OnWindowHidden()
    {
        SettingsPane.PersistPendingEdits();
        HideLaunchInfo();
    }

    private void MainPage_Loaded(object sender, RoutedEventArgs e)
    {
        // 必须在 Loaded 之后恢复：NavigationView 应用模板时会把 IsPaneOpen 重置为 true，
        // 在构造函数里设 false 会被覆盖，而且那次重置会误触发回调把 store 写回 expanded。
        ApplySavedSidebarState();
        _sidebarStateRestored = true;

        SearchBox.Focus(FocusState.Programmatic);

        // WinUI 内置设置项的文字来自系统资源（本机显示为英文 “Settings”），统一改成中文“设置”。
        if (RootNavigation.SettingsItem is NavigationViewItem settingsItem)
        {
            settingsItem.Content = "设置";
            settingsItem.Icon = new FontIcon { Glyph = "\uE713" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(settingsItem, "设置");
        }
    }

    private void PopulateNavigation()
    {
        RebuildNavigationItems();
    }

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
            if (_isSettingsOpen && RootNavigation.SettingsItem is NavigationViewItem settingsItem)
            {
                foreach (var item in RootNavigation.MenuItems.OfType<NavigationViewItem>())
                {
                    item.IsSelected = false;
                }
                RootNavigation.SelectedItem = settingsItem;
                settingsItem.IsSelected = true;
            }
            else if (selectedItem is not null)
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

        // 选中内置“设置”项时不改动当前分组；设置页的显示由 ItemInvoked 处理。
        if (args.IsSettingsSelected)
        {
            return;
        }

        if (args.SelectedItem is NavigationViewItem item && item.Tag is string id)
        {
            // 从设置页点左侧分组 → 直接切回应用列表。
            CloseSettingsPane();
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

    private void NavigationView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            OpenSettings(null);
        }
    }

    // ===== 启动应用提示（InfoBar，底部居中） =====

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _launchInfoTimer;

    private void OnLaunchStarting(AppEntry entry)
    {
        ShowLaunchInfo(InfoBarSeverity.Informational, "正在启动…", entry.DisplayName, autoHideMs: 0);
    }

    private void OnLaunchCompleted(AppEntry entry, bool ok)
    {
        if (ok)
        {
            ShowLaunchInfo(InfoBarSeverity.Success, "已启动", entry.DisplayName, autoHideMs: 2200);
        }
        else
        {
            ShowLaunchInfo(InfoBarSeverity.Error, "启动失败",
                $"无法启动“{entry.DisplayName}”，请检查应用是否仍然存在或快捷方式是否有效。",
                autoHideMs: 5000);
        }
    }

    private void ShowLaunchInfo(InfoBarSeverity severity, string title, string message, int autoHideMs)
    {
        _launchInfoTimer?.Stop();
        LaunchInfoBar.Severity = severity;
        LaunchInfoBar.Title = title;
        LaunchInfoBar.Message = message;
        LaunchInfoBar.IsOpen = true;

        if (autoHideMs > 0)
        {
            var timer = _launchInfoTimer ??= DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(autoHideMs);
            timer.IsRepeating = false;
            timer.Tick -= OnLaunchInfoTimerTick;
            timer.Tick += OnLaunchInfoTimerTick;
            timer.Start();
        }
    }

    private void OnLaunchInfoTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        LaunchInfoBar.IsOpen = false;
    }

    private void HideLaunchInfo()
    {
        _launchInfoTimer?.Stop();
        LaunchInfoBar.IsOpen = false;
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

        // 从文件夹中打开：定位并选中应用的真实目标（商店应用定位到 appsFolder 中的条目）。
        if (entry.Kind != AppEntryKind.Url)
        {
            var openLocationItem = new MenuFlyoutItem
            {
                Text = "从文件夹中打开",
                Icon = new FontIcon { Glyph = "\uE838" }
            };
            openLocationItem.Click += (_, _) => OpenInFileExplorer(entry);
            menu.Items.Add(openLocationItem);
        }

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

    private void OpenInFileExplorer(AppEntry entry)
    {
        if (App.Services?.Launch.OpenInFileExplorer(entry) == true)
        {
            return;
        }

        ShowLaunchInfo(InfoBarSeverity.Error, "无法打开文件位置",
            $"未找到“{entry.DisplayName}”在文件资源管理器中的位置，应用可能已被移动或卸载。",
            autoHideMs: 5000);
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
        if (_isSettingsOpen)
        {
            if (e.Key == VirtualKey.Escape)
            {
                // 详情页先返回设置首页；再按 Esc 回到应用列表。
                if (!SettingsPane.HandleBack())
                {
                    ExitSettingsToLibrary();
                }
                e.Handled = true;
                return;
            }

            base.OnKeyDown(e);
            return;
        }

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
