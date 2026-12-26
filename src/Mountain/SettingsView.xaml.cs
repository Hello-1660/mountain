using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mountain.Data;
using Mountain.Services;
using Mountain.ViewModels;
using Windows.Storage.Pickers;
using Windows.System;

namespace Mountain;

/// <summary>
/// 设置页的已移除应用行（DataTemplate 绑定用）。
/// </summary>
public sealed class RemovedAppItem
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public string IconGlyph { get; set; } = "\uE7C5";

    public string ButtonText { get; set; } = "重新添加";

    public bool ButtonEnabled { get; set; } = true;
}

/// <summary>
/// 内嵌设置页（不再是独立的 ContentDialog）：与应用列表同级、直接显示在主窗口右侧内容区。
/// 首页是 Windows 设置风格的分组条目（图标 + 标题/说明 + 箭头），点击条目进入对应分类详情：
/// 外观 / 启动方式 / Dock 外观 / 应用管理 / 关于与更新。
/// 入口：<see cref="Activate"/>（null = 首页，或 "appearance"/"launch"/"dock"/"apps"/"about"）。
/// </summary>
public sealed partial class SettingsView : UserControl
{
    private readonly CatalogService? _catalog;

    private StartupController? _startupController;
    private AppTheme _selectedTheme = AppTheme.System;
    private string? _restoringId;
    private bool _initializingSliders = true;
    private bool _initializingDockOptions = true;
    private bool _initializingLaunchOptions = true;
    private bool _initializingUpdateOptions = true;
    private bool _startupSyncing;
    private bool _startupLoaded;
    private bool _addBusy;
    private bool _refreshBusy;
    private bool _cleaned;
    private bool _subscribed;
    private bool _active;
    private bool _manualUpdateCheckRunning;
    private bool _startupLoading;

    // 首页摘要数据（由 RefreshManagementView 缓存，避免每次刷新首页都重新读一遍磁盘）。
    private int _appCount;
    private int _removedCount;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _pendingEditSaveTimer;

    private Button[] _settingRows = Array.Empty<Button>();

    public ObservableCollection<RemovedAppItem> RemovedApps { get; } = new();

    public SettingsView()
    {
        InitializeComponent();

        RemovedAppsList.ItemsSource = RemovedApps;

        _settingRows = new[] { ThemeRow, LaunchRow, DockRow, ManageRow, AboutRow };

        _pendingEditSaveTimer = App.DispatcherQueue?.CreateTimer();
        if (_pendingEditSaveTimer is not null)
        {
            _pendingEditSaveTimer.IsRepeating = false;
            _pendingEditSaveTimer.Tick += OnPendingEditSaveTimerTick;
        }

        var services = App.Services;
        _catalog = services?.Catalog;
        var ui = services?.Store.LoadStore().Ui;
        var dockVm = App.Dock?.ViewModel;

        var doubleClick = ui?.LaunchOnDoubleClick == true;
        DoubleClickRadio.IsChecked = doubleClick;
        SingleClickRadio.IsChecked = !doubleClick;

        var iconSize = dockVm?.IconSize
                       ?? (ui is not null && ui.DockIconSize > 0 ? ui.DockIconSize : 44);
        var spacing = dockVm?.ItemSpacing
                      ?? (ui is not null && ui.DockSpacing >= 0 ? ui.DockSpacing : 10);
        iconSize = Math.Clamp(iconSize, 28, 64);
        spacing = Math.Clamp(spacing, 0, 24);

        IconSizeSlider.Value = iconSize;
        SpacingSlider.Value = spacing;
        _initializingSliders = false;
        UpdateSliderValueLabels();

        var backdrop = ui?.DockBackdrop?.Trim().ToLowerInvariant() ?? DockViewModel.BackdropAcrylic;
        DockGlassRadio.IsChecked = backdrop == "acrylic";
        DockSolidRadio.IsChecked = backdrop == "solid";
        DockTransparentRadio.IsChecked = backdrop == "transparent";
        DockClockToggle.IsOn = ui?.DockShowClock ?? true;
        _initializingDockOptions = false;

        CloseLauncherAfterLaunchToggle.IsOn = ui?.CloseLauncherAfterLaunch == true;
        _initializingLaunchOptions = false;

        UpdateNotificationsToggle.IsOn = ui?.UpdateNotifications ?? true;
        _initializingUpdateOptions = false;

        _selectedTheme = services?.Theme.Current ?? AppTheme.System;
        ApplyThemeToView(_selectedTheme);
        UpdateThemeSelection();

        if (services?.Updates is { } updates)
        {
            AppVersionText.Text = $"版本 {updates.CurrentVersion}";
            UpdateCheckStatusText.Text = $"当前版本 v{updates.CurrentVersion}";
        }

        UpdateBusyState();
    }

    // ===== 生命周期（由 MainPage 控制） =====

    /// <summary>
    /// 显示设置页。null / 空 → 设置首页；"appearance" / "launch" / "dock" / "apps" / "about" → 对应详情。
    /// </summary>
    public void Activate(string? category = null)
    {
        _active = true;

        if (!_subscribed)
        {
            _subscribed = true;
            App.CatalogChanged += OnCatalogChanged;
            App.StoreChanged += OnAppStoreChanged;
        }

        RefreshManagementView();
        RefreshSummaries();

        // 每次进入设置都重新读取开机自启状态（托盘菜单或系统“启动应用”可能刚改过它）。
        _ = LoadStartupStateAsync();

        if (SettingsSearchBox is not null)
        {
            SettingsSearchBox.Text = string.Empty;
        }

        if (TryParseCategory(category, out var index))
        {
            ShowCategory(index);
        }
        else
        {
            ShowLanding();
            try
            {
                LandingScrollViewer.ChangeView(null, 0, null, true);
            }
            catch
            {
                // 未加载时 ChangeView 可能失败，忽略
            }
        }
    }

    /// <summary>离开设置页（切回应用列表 / 窗口隐藏前）：落盘未保存的编辑并停止计时器。</summary>
    public void Deactivate()
    {
        _active = false;
        _pendingEditSaveTimer?.Stop();
        PersistPendingEdits();
    }

    /// <summary>启动台窗口真关闭时退订静态事件。</summary>
    public void Detach()
    {
        if (_cleaned)
        {
            return;
        }

        _cleaned = true;
        if (_subscribed)
        {
            _subscribed = false;
            App.CatalogChanged -= OnCatalogChanged;
            App.StoreChanged -= OnAppStoreChanged;
        }
        _pendingEditSaveTimer?.Stop();
    }

    /// <summary>Esc：详情页 → 设置首页（返回 true 表示已处理）；首页 → false 由 MainPage 退回应用列表。</summary>
    public bool HandleBack()
    {
        if (!_active)
        {
            return false;
        }

        if (DetailPanel.Visibility == Visibility.Visible)
        {
            ShowLanding();
            return true;
        }

        return false;
    }

    // ===== 首页 / 详情切换 =====

    private static readonly string[] CategoryKeys = { "appearance", "launch", "dock", "apps", "about" };

    private static bool TryParseCategory(string? key, out int index)
    {
        index = -1;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        index = Array.FindIndex(CategoryKeys,
            k => string.Equals(k, key.Trim(), StringComparison.OrdinalIgnoreCase));
        return index >= 0;
    }

    private void SettingsRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key } && TryParseCategory(key, out var index))
        {
            ShowCategory(index);
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => ShowLanding();

    private void ShowLanding()
    {
        LandingPanel.Visibility = Visibility.Visible;
        DetailPanel.Visibility = Visibility.Collapsed;
        RefreshSummaries();
    }

    private void ShowCategory(int index)
    {
        if (index < 0 || AppearancePanel is null)
        {
            return;
        }

        LandingPanel.Visibility = Visibility.Collapsed;
        DetailPanel.Visibility = Visibility.Visible;

        AppearancePanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        LaunchPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        DockPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        AppManagementPanel.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        AboutPanel.Visibility = index == 4 ? Visibility.Visible : Visibility.Collapsed;

        switch (index)
        {
            case 0:
                PageTitleText.Text = "外观";
                PageSubtitleText.Text = "选择界面主题，切换后立即应用并保存。";
                break;
            case 1:
                PageTitleText.Text = "启动方式";
                PageSubtitleText.Text = "设置启动台里单击 / 双击启动，以及登录 Windows 后是否自动启动。";
                break;
            case 2:
                PageTitleText.Text = "Dock 外观";
                PageSubtitleText.Text = "调整 Dock 的尺寸、背景材质与时钟小组件；滑杆会实时预览，返回时自动保存。";
                break;
            case 3:
                PageTitleText.Text = "应用管理";
                PageSubtitleText.Text = "手动补充应用、刷新应用列表，并重新添加已移除的应用。";
                break;
            default:
                PageTitleText.Text = "关于与更新";
                PageSubtitleText.Text = "查看当前版本、访问官网并设置是否接收新版本通知。";
                break;
        }

        try
        {
            ContentScrollViewer.ChangeView(null, 0, null, true);
        }
        catch
        {
            // 未加载时忽略
        }
    }

    private void RefreshSummaries()
    {
        if (ThemeSummaryText is null)
        {
            return;
        }

        var services = App.Services;
        var ui = services?.Store.LoadStore().Ui;
        var theme = services?.Theme.Current ?? _selectedTheme;
        ThemeSummaryText.Text = theme switch
        {
            AppTheme.Light => "浅色 · 明亮清爽的界面",
            AppTheme.Dark => "深色 · 柔和低亮的暗色",
            _ => "跟随系统 · 随 Windows 自动切换"
        };

        LaunchSummaryText.Text = ui?.LaunchOnDoubleClick == true
            ? "双击启动应用 · 单击只选中"
            : "单击启动应用";

        // 设置页在独立启动台进程里运行，此时没有本地 DockViewModel；按同一份 store 计算摘要，
        // 真正的 Dock 由常驻进程监听 store.json 变化后刷新。
        var iconSize = App.Dock?.ViewModel?.IconSize
                       ?? (ui is not null && ui.DockIconSize > 0 ? ui.DockIconSize : 44);
        var spacing = App.Dock?.ViewModel?.ItemSpacing
                      ?? (ui is not null && ui.DockSpacing >= 0 ? ui.DockSpacing : 10);
        var backdrop = (App.Dock?.ViewModel?.DockBackdropMode ?? ui?.DockBackdrop ?? DockViewModel.BackdropAcrylic)
            .Trim().ToLowerInvariant();
        var backdropLabel = backdrop == DockViewModel.BackdropTransparent.ToLowerInvariant()
            ? "纯透明"
            : backdrop == DockViewModel.BackdropSolid.ToLowerInvariant()
                ? "纯色"
                : "通透玻璃";
        DockSummaryText.Text = $"{iconSize} px 图标 · {spacing} px 间距 · {backdropLabel}";

        ManageSummaryText.Text = _removedCount > 0
            ? $"共 {_appCount} 个应用 · 已移除 {_removedCount} 个"
            : $"共 {_appCount} 个应用 · 可添加、刷新或恢复已移除的应用";

        if (services?.Updates is { } updates)
        {
            AboutSummaryText.Text = $"版本 {updates.CurrentVersion} · 官网、更新通知与检查更新";
        }

        UpdateStartupSummary();
    }

    private void UpdateStartupSummary()
    {
        if (LaunchSummaryText is null)
        {
            return;
        }

        var ui = App.Services?.Store.LoadStore().Ui;
        var mode = ui?.LaunchOnDoubleClick == true ? "双击启动" : "单击启动";
        var closeSuffix = ui?.CloseLauncherAfterLaunch == true ? " · 启动后关闭启动台" : "";
        var startup = !_startupLoaded
            ? "正在读取开机自启状态…"
            : _startupController is null
                ? "当前环境无法设置开机自启"
                : _startupController.State switch
                {
                    StartupState.Enabled => "开机自启已开启",
                    StartupState.DisabledByUser => "开机自启已被系统禁用",
                    StartupState.DisabledByPolicy => "开机自启被系统策略禁止",
                    _ => "开机自启已关闭"
                };

        LaunchSummaryText.Text = $"{mode}{closeSuffix} · {startup}";
    }

    // ===== 设置首页搜索（“查找设置”） =====

    private void SettingsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ThemeRow is null || _settingRows.Length == 0)
        {
            return;
        }

        var query = SettingsSearchBox.Text.Trim();
        var anyVisible = false;

        foreach (var row in _settingRows)
        {
            var visible = query.Length == 0 ||
                          CollectRowText(row).Contains(query, StringComparison.OrdinalIgnoreCase);
            row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            anyVisible |= visible;
        }

        AppearanceSection.Visibility = ThemeRow.Visibility;
        StartupDockSection.Visibility = LaunchRow.Visibility == Visibility.Visible ||
                                        DockRow.Visibility == Visibility.Visible
            ? Visibility.Visible
            : Visibility.Collapsed;
        AppsSection.Visibility = ManageRow.Visibility;
        AboutSection.Visibility = AboutRow.Visibility;

        SettingsSearchEmptyText.Visibility = anyVisible ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string CollectRowText(DependencyObject node)
    {
        var builder = new StringBuilder();
        if (node is TextBlock textBlock)
        {
            builder.Append(textBlock.Text).Append(' ');
        }

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            builder.Append(CollectRowText(VisualTreeHelper.GetChild(node, i)));
        }

        return builder.ToString();
    }

    // ===== 保存与清理 =====

    private void OnPendingEditSaveTimerTick(object sender, object args)
    {
        _pendingEditSaveTimer?.Stop();
        PersistPendingEdits();
    }

    private void SchedulePendingEditSave()
    {
        if (_pendingEditSaveTimer is null)
        {
            return;
        }

        _pendingEditSaveTimer.Stop();
        _pendingEditSaveTimer.Interval = TimeSpan.FromMilliseconds(350);
        _pendingEditSaveTimer.Start();
    }

    private void OnAppStoreChanged()
    {
        try
        {
            RefreshSummaries();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings] StoreChanged summary refresh failed: {ex.Message}");
        }
    }

    /// <summary>
    /// 把启动方式与 Dock 外观的待保存编辑写入 store；幂等，只有值变化时才写盘。
    /// 在切换主题、刷新/添加/恢复应用之前、离开设置页或窗口隐藏前调用，
    /// 这样 App.StoreChanged 触发的 Dock 重载不会把实时预览回退成旧值。
    /// 主题和开机自启在操作时已即时落盘。
    /// </summary>
    public void PersistPendingEdits()
    {
        var services = App.Services;
        if (services is null || IconSizeSlider is null || SpacingSlider is null || DoubleClickRadio is null)
        {
            return;
        }

        try
        {
            var iconSize = Math.Clamp((int)Math.Round(IconSizeSlider.Value), 28, 64);
            var spacing = Math.Clamp((int)Math.Round(SpacingSlider.Value), 0, 24);
            var doubleClick = DoubleClickRadio.IsChecked == true;
            var closeLauncherAfterLaunch = CloseLauncherAfterLaunchToggle?.IsOn == true;
            var backdrop = GetSelectedBackdropMode();
            var showClock = DockClockToggle?.IsOn ?? true;
            var updateNotifications = UpdateNotificationsToggle?.IsOn ?? true;

            var store = services.Store.LoadStore();
            store.Ui ??= new UiSettingsDto();
            var changed = false;

            if (store.Ui.LaunchOnDoubleClick != doubleClick)
            {
                store.Ui.LaunchOnDoubleClick = doubleClick;
                changed = true;
            }

            if (store.Ui.CloseLauncherAfterLaunch != closeLauncherAfterLaunch)
            {
                store.Ui.CloseLauncherAfterLaunch = closeLauncherAfterLaunch;
                changed = true;
            }

            if (store.Ui.DockIconSize != iconSize)
            {
                store.Ui.DockIconSize = iconSize;
                changed = true;
            }

            if (store.Ui.DockSpacing != spacing)
            {
                store.Ui.DockSpacing = spacing;
                changed = true;
            }

            if (!string.Equals(store.Ui.DockBackdrop, backdrop, StringComparison.OrdinalIgnoreCase))
            {
                store.Ui.DockBackdrop = backdrop;
                changed = true;
            }

            if (store.Ui.DockShowClock != showClock)
            {
                store.Ui.DockShowClock = showClock;
                changed = true;
            }

            if (store.Ui.UpdateNotifications != updateNotifications)
            {
                store.Ui.UpdateNotifications = updateNotifications;
                changed = true;
            }

            if (changed)
            {
                services.Store.SaveStore(store);
            }

            var dockVm = App.Dock?.ViewModel;
            if (dockVm is not null)
            {
                if (dockVm.IconSize != iconSize)
                {
                    dockVm.IconSize = iconSize;
                }

                if (dockVm.ItemSpacing != spacing)
                {
                    dockVm.ItemSpacing = spacing;
                }

                if (!string.Equals(dockVm.DockBackdropMode, backdrop, StringComparison.OrdinalIgnoreCase))
                {
                    dockVm.DockBackdropMode = backdrop;
                }

                if (dockVm.DockShowClock != showClock)
                {
                    dockVm.DockShowClock = showClock;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings] PersistPendingEdits failed: {ex.Message}");
        }
    }

    // ===== 外观与主题 =====

    private void ThemeCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } ||
            !Enum.TryParse<AppTheme>(tag, ignoreCase: true, out var theme))
        {
            return;
        }

        _selectedTheme = theme;

        // App.ApplyTheme 会保存 store 并触发 StoreChanged → DockViewModel.LoadAppearance 从 store 重读。
        // 先把滑杆/启动方式等未落盘的编辑写入，避免刚拖好的 Dock 预览被旧 store 值覆盖。
        PersistPendingEdits();

        App.ApplyTheme(theme);
        ApplyThemeToView(theme);
        UpdateThemeSelection();
        RefreshSummaries();
    }

    private void ApplyThemeToView(AppTheme theme)
    {
        var elementTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        // 设置页现在是主窗口内容的一部分；同步自身 RequestedTheme 让换肤立即生效（与主窗口根元素一致）。
        RequestedTheme = elementTheme;
        if (SettingsRoot is not null)
        {
            SettingsRoot.RequestedTheme = elementTheme;
        }
    }

    private void UpdateThemeSelection()
    {
        var system = _selectedTheme == AppTheme.System;
        var light = _selectedTheme == AppTheme.Light;
        var dark = _selectedTheme == AppTheme.Dark;

        ThemeSystemCheck.Visibility = system ? Visibility.Visible : Visibility.Collapsed;
        ThemeSystemSelectedBorder.Visibility = system ? Visibility.Visible : Visibility.Collapsed;
        ThemeLightCheck.Visibility = light ? Visibility.Visible : Visibility.Collapsed;
        ThemeLightSelectedBorder.Visibility = light ? Visibility.Visible : Visibility.Collapsed;
        ThemeDarkCheck.Visibility = dark ? Visibility.Visible : Visibility.Collapsed;
        ThemeDarkSelectedBorder.Visibility = dark ? Visibility.Visible : Visibility.Collapsed;
    }

    // ===== Dock 外观 =====

    private void IconSizeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        var value = (int)Math.Round(e.NewValue);
        if (IconSizeValueText is not null)
        {
            IconSizeValueText.Text = $"{value} px";
        }

        if (!_initializingSliders)
        {
            SchedulePendingEditSave();
        }
    }

    private void SpacingSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        var value = (int)Math.Round(e.NewValue);
        if (SpacingValueText is not null)
        {
            SpacingValueText.Text = $"{value} px";
        }

        if (!_initializingSliders)
        {
            SchedulePendingEditSave();
        }
    }

    private void DockBackdrop_Checked(object sender, RoutedEventArgs e)
    {
        if (_initializingDockOptions)
        {
            return;
        }

        // 立即落盘；常驻 Dock 进程监听 store.json 后切换背景预览。
        PersistPendingEdits();
    }

    private string GetSelectedBackdropMode()
    {
        if (DockTransparentRadio?.IsChecked == true)
        {
            return DockViewModel.BackdropTransparent;
        }

        if (DockSolidRadio?.IsChecked == true)
        {
            return DockViewModel.BackdropSolid;
        }

        return DockViewModel.BackdropAcrylic;
    }

    private void DockClockToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializingDockOptions || DockClockToggle is null)
        {
            return;
        }

        PersistPendingEdits();
    }

    private void UpdateSliderValueLabels()
    {
        IconSizeValueText.Text = $"{(int)Math.Round(IconSizeSlider.Value)} px";
        SpacingValueText.Text = $"{(int)Math.Round(SpacingSlider.Value)} px";
    }

    // ===== 启动方式 / 开机自动启动 =====

    private async Task LoadStartupStateAsync()
    {
        if (_startupLoading)
        {
            return;
        }

        _startupLoading = true;
        try
        {
            _startupController = await StartupController.CreateAsync();
        }
        catch
        {
            _startupController = null;
        }

        _startupSyncing = true;
        try
        {
            StartupToggle.IsEnabled = _startupController is not null;
            if (_startupController is null)
            {
                StartupToggle.IsOn = false;
                ShowStartupHint("当前环境无法设置开机自启。");
                return;
            }

            var state = _startupController.State;
            StartupToggle.IsOn = state == StartupState.Enabled;

            if (state == StartupState.DisabledByUser)
            {
                ShowStartupHint("系统“启动应用”中已禁用本应用，请到任务管理器 → 启动应用里允许。");
            }
            else if (state == StartupState.DisabledByPolicy)
            {
                ShowStartupHint("系统策略不允许本应用开机自启。");
            }
            else
            {
                HideStartupHint();
            }
        }
        finally
        {
            _startupSyncing = false;
            _startupLoaded = true;
            _startupLoading = false;
            UpdateStartupSummary();
        }
    }

    private void CloseLauncherAfterLaunchToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializingLaunchOptions)
        {
            return;
        }

        // 立即落盘；启动台下次启动应用时按 store 里的最新值决定是否关闭窗口。
        PersistPendingEdits();
    }

    private async void StartupToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_startupSyncing || _startupController is null)
        {
            return;
        }

        _startupSyncing = true;
        StartupToggle.IsEnabled = false;
        try
        {
            if (StartupToggle.IsOn)
            {
                var state = await _startupController.RequestEnableAsync();
                var enabled = state == StartupState.Enabled;
                if (enabled)
                {
                    HideStartupHint();
                }
                else
                {
                    StartupToggle.IsOn = false;
                    ShowStartupHint(state == StartupState.DisabledByUser
                        ? "系统“启动应用”中已禁用本应用，请到任务管理器 → 启动应用里允许。"
                        : "系统策略不允许本应用开机自启。");
                }
            }
            else
            {
                _startupController.Disable();
                HideStartupHint();
            }
        }
        catch
        {
            StartupToggle.IsOn = false;
            ShowStartupHint("无法修改开机自启设置，请稍后重试。");
        }
        finally
        {
            _startupSyncing = false;
            StartupToggle.IsEnabled = _startupController is not null;
            UpdateStartupSummary();
            App.NotifyStartupStateChanged();
        }
    }

    private void ShowStartupHint(string message)
    {
        StartupHint.Text = message;
        StartupHint.Visibility = Visibility.Visible;
    }

    private void HideStartupHint() => StartupHint.Visibility = Visibility.Collapsed;

    // ===== 关于与更新 =====

    private void UpdateNotificationsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializingUpdateOptions)
        {
            return;
        }

        // 先固化 Dock 滑杆等待保存编辑，避免随后 StoreChanged 把实时预览回退。
        PersistPendingEdits();
    }

    private void OpenWebsiteButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(UpdateService.WebsiteUrl) { UseShellExecute = true });
        }
        catch
        {
            // 忽略
        }
    }

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        var services = App.Services;
        if (services is null || _manualUpdateCheckRunning)
        {
            return;
        }

        _manualUpdateCheckRunning = true;
        CheckUpdatesButton.IsEnabled = false;
        UpdateCheckStatusText.Text = "正在检查更新…";
        try
        {
            var result = await services.Updates.CheckAsync(manual: true);
            UpdateCheckStatusText.Text = result.Message;
            if (result.Status == UpdateCheckStatus.UpdateAvailable && result.Info is { } info)
            {
                var xamlRoot = XamlRoot;
                if (xamlRoot is not null)
                {
                    // 设置页已是主窗口内容的一部分，直接在同一个 XamlRoot 上弹更新提示即可。
                    await UpdateDialog.ShowAsync(xamlRoot, info, services.Updates);
                }
            }
        }
        catch (Exception ex)
        {
            UpdateCheckStatusText.Text = $"检查更新失败：{ex.Message}";
        }
        finally
        {
            _manualUpdateCheckRunning = false;
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    // ===== 应用管理 =====

    private void OnCatalogChanged()
    {
        if (_cleaned)
        {
            return;
        }

        try
        {
            RefreshManagementView();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings] CatalogChanged refresh failed: {ex.Message}");
        }
    }

    private void RefreshManagementView()
    {
        try
        {
            var catalog = _catalog?.Load();
            var apps = catalog?.Apps?.Count ?? 0;
            _appCount = apps;
            AppSummaryText.Text = catalog is null ? "应用目录不可用" : $"共 {apps} 个应用";

            var scannedAt = catalog?.ScannedAt ?? 0;
            ScanTimeText.Text = scannedAt > 0
                ? $"上次扫描：{FormatScanTime(scannedAt)}"
                : "上次扫描：尚未扫描";

            var removed = _catalog?.GetRemovedApps() ?? Array.Empty<ScannedAppDto>();
            _removedCount = removed.Count;
            RemovedCountText.Text = $"已移除 {removed.Count} 个";
            RebuildRemovedList(removed);
            RefreshSummaries();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings] RefreshManagementView failed: {ex.Message}");
        }
    }

    private static string FormatScanTime(long unixMs)
    {
        try
        {
            var local = DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime();
            return local.Date == DateTimeOffset.Now.Date
                ? $"今天 {local:HH:mm}"
                : local.ToString("yyyy-MM-dd HH:mm");
        }
        catch
        {
            return "未知";
        }
    }

    private static string GetDisplayName(ScannedAppDto app)
    {
        if (!string.IsNullOrWhiteSpace(app.Name) &&
            !string.Equals(app.Name, app.Id, StringComparison.OrdinalIgnoreCase))
        {
            return app.Name;
        }

        try
        {
            var source = !string.IsNullOrWhiteSpace(app.Path) ? app.Path : app.Id;
            var fileName = Path.GetFileNameWithoutExtension(source);
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                return fileName;
            }
        }
        catch
        {
            // 非法路径字符：退回原 id
        }

        return string.IsNullOrWhiteSpace(app.Id) ? "未知应用" : app.Id;
    }

    private void RebuildRemovedList(IReadOnlyList<ScannedAppDto>? removed = null)
    {
        if (RemovedApps is null)
        {
            return;
        }

        var apps = removed ?? _catalog?.GetRemovedApps() ?? Array.Empty<ScannedAppDto>();
        var anyBusy = _addBusy || _refreshBusy || _restoringId is not null;

        RemovedApps.Clear();
        foreach (var app in apps)
        {
            var id = app.Id ?? string.Empty;
            var isRestoring = _restoringId is not null &&
                              string.Equals(_restoringId, id, StringComparison.OrdinalIgnoreCase);
            var path = !string.IsNullOrWhiteSpace(app.Path)
                ? app.Path!
                : (app.TargetPath ?? app.Id ?? string.Empty);

            RemovedApps.Add(new RemovedAppItem
            {
                Id = id,
                Name = GetDisplayName(app),
                Path = path,
                IconGlyph = string.IsNullOrEmpty(app.Aumid) ? "\uE7C5" : "\uE7F0",
                ButtonText = isRestoring ? "正在重新添加…" : "重新添加",
                ButtonEnabled = !anyBusy
            });
        }

        if (RemovedEmptyText is not null)
        {
            RemovedEmptyText.Visibility = RemovedApps.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private async void RestoreRemovedButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RemovedAppItem item })
        {
            return;
        }

        await RestoreRemovedAppAsync(item.Id, item.Name);
    }

    private async Task RestoreRemovedAppAsync(string id, string displayName)
    {
        if (_catalog is null || _addBusy || _refreshBusy || _restoringId is not null)
        {
            return;
        }

        // Restore 会写 catalog/store 并触发 StoreChanged；先固化 Dock 滑杆等编辑，避免预览被重置。
        PersistPendingEdits();

        _restoringId = id;
        RemovedInfoBar.IsOpen = false;
        UpdateBusyState();

        bool restored;
        try
        {
            restored = await Task.Run(() => _catalog.Restore(id));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings] Restore({id}) failed: {ex}");
            restored = false;
        }

        _restoringId = null;

        if (restored)
        {
            App.NotifyCatalogChanged();
            RefreshManagementView();
            ShowRemovedInfo(InfoBarSeverity.Success, "已重新添加",
                $"已将“{displayName}”重新添加到启动台。");
        }
        else
        {
            RebuildRemovedList();
            ShowRemovedInfo(InfoBarSeverity.Error, "重新添加失败",
                $"未能重新添加“{displayName}”：应用可能已卸载，或快捷方式已失效。");
        }

        UpdateBusyState();
    }

    private async void AddAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (_catalog is null || _addBusy || _refreshBusy || _restoringId is not null)
        {
            return;
        }

        AddAppInfoBar.IsOpen = false;
        _addBusy = true;
        UpdateBusyState();

        string? path;
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add(".exe");
            picker.FileTypeFilter.Add(".lnk");
            picker.FileTypeFilter.Add(".cmd");
            picker.FileTypeFilter.Add(".bat");
            picker.FileTypeFilter.Add(".url");
            picker.FileTypeFilter.Add("*");

            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            var file = await picker.PickSingleFileAsync();
            path = file?.Path;
        }
        catch (Exception ex)
        {
            _addBusy = false;
            UpdateBusyState();
            ShowAddInfo(InfoBarSeverity.Error, "无法打开文件选择器", ex.Message);
            return;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            // 用户取消选择：不做任何改动。
            _addBusy = false;
            UpdateBusyState();
            return;
        }

        var filePath = path!;
        // AddManual 可能保存 catalog/store 并触发 StoreChanged；先固化 Dock 滑杆等编辑。
        PersistPendingEdits();
        ShowAddInfo(InfoBarSeverity.Informational, "正在添加…", "正在读取所选应用的信息。");

        try
        {
            var beforeIds = new HashSet<string>(
                _catalog.Load().Apps.Select(a => a.Id),
                StringComparer.OrdinalIgnoreCase);

            var added = await Task.Run(() => _catalog.AddManual(filePath));
            if (added is null)
            {
                ShowAddInfo(InfoBarSeverity.Error, "添加失败",
                    "文件不存在，或无法作为应用添加到启动台。");
            }
            else
            {
                var alreadyPresent = beforeIds.Contains(added.Id);
                var name = GetDisplayName(added);
                App.NotifyCatalogChanged();
                RefreshManagementView();

                if (alreadyPresent)
                {
                    ShowAddInfo(InfoBarSeverity.Informational, "应用已在启动台中",
                        $"“{name}”已经存在，无需重复添加。");
                }
                else
                {
                    ShowAddInfo(InfoBarSeverity.Success, "已添加应用",
                        $"“{name}”已加入启动台。");
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings] AddManual failed: {ex}");
            ShowAddInfo(InfoBarSeverity.Error, "添加失败", ex.Message);
        }
        finally
        {
            _addBusy = false;
            UpdateBusyState();
        }
    }

    private async void RefreshAppsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_addBusy || _refreshBusy || _restoringId is not null)
        {
            return;
        }

        // 扫描保存 catalog 也会触发 StoreChanged；先固化 Dock 滑杆等编辑，避免预览被重置。
        PersistPendingEdits();

        _refreshBusy = true;
        UpdateBusyState();
        ShowRefreshInfo(InfoBarSeverity.Informational, "正在扫描…",
            "正在重新读取快捷方式和商店应用，请稍候。");

        bool ok;
        try
        {
            ok = await App.RefreshCatalogAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Settings] RefreshCatalogAsync failed: {ex}");
            ok = false;
        }

        _refreshBusy = false;

        if (ok)
        {
            RefreshManagementView();
            var count = _catalog?.Load().Apps.Count ?? 0;
            ShowRefreshInfo(InfoBarSeverity.Success, $"已刷新 · 共 {count} 个应用",
                string.Empty);
        }
        else
        {
            ShowRefreshInfo(InfoBarSeverity.Error, "刷新失败",
                "未能完成应用扫描，请稍后重试。");
        }

        UpdateBusyState();
    }

    private void UpdateBusyState()
    {
        if (AddAppButton is null || RefreshAppsButton is null || RefreshProgressRing is null)
        {
            return;
        }

        var anyBusy = _addBusy || _refreshBusy || _restoringId is not null;
        AddAppButton.IsEnabled = !anyBusy;
        RefreshAppsButton.IsEnabled = !anyBusy;
        RefreshProgressRing.IsActive = _refreshBusy;
        RefreshProgressRing.Visibility = _refreshBusy ? Visibility.Visible : Visibility.Collapsed;

        RebuildRemovedList();
    }

    private void ShowAddInfo(InfoBarSeverity severity, string title, string message)
    {
        AddAppInfoBar.Severity = severity;
        AddAppInfoBar.Title = title;
        AddAppInfoBar.Message = message;
        AddAppInfoBar.IsOpen = true;
    }

    private void ShowRefreshInfo(InfoBarSeverity severity, string title, string message)
    {
        RefreshInfoBar.Severity = severity;
        RefreshInfoBar.Title = title;
        RefreshInfoBar.Message = message;
        RefreshInfoBar.IsOpen = true;
    }

    private void ShowRemovedInfo(InfoBarSeverity severity, string title, string message)
    {
        RemovedInfoBar.Severity = severity;
        RemovedInfoBar.Title = title;
        RemovedInfoBar.Message = message;
        RemovedInfoBar.IsOpen = true;
    }
}
