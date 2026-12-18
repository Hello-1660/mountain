using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Mountain.Data;
using Mountain.Services;
using Windows.Storage.Pickers;
using Windows.System;

namespace Mountain;

/// <summary>
/// 设置对话框的已移除应用行（DataTemplate 绑定用）。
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
/// 统一设置对话框：外观 / 启动与 Dock / 应用管理（手动添加、立即刷新、已移除应用）。
/// 入口签名保持 <see cref="ShowAsync(XamlRoot)"/>，由启动台导航栏与托盘菜单调用。
/// </summary>
public sealed partial class SettingsDialog : ContentDialog
{
    private static int _isOpen;

    /// <summary>设置对话框是否正在显示（自动更新弹窗先避开它，ContentDialog 不能同时开两个）。</summary>
    public static bool IsOpen => Volatile.Read(ref _isOpen) == 1;

    private readonly CatalogService? _catalog;

    private StartupController? _startupController;
    private AppTheme _selectedTheme = AppTheme.System;
    private string? _restoringId;
    private bool _initializingSliders = true;
    private bool _initializingDockOptions = true;
    private bool _initializingUpdateOptions = true;
    private bool _startupSyncing;
    private bool _addBusy;
    private bool _refreshBusy;
    private bool _cleaned;
    private bool _catalogChangedSubscribed;
    private bool _initialized;
    private bool _manualUpdateCheckRunning;

    public ObservableCollection<RemovedAppItem> RemovedApps { get; } = new();

    /// <summary>手动“检查更新”发现可用更新时暂存；设置对话框关闭后由 ShowAsync 弹出更新提示。</summary>
    public UpdateInfo? PendingUpdate { get; private set; }

    public SettingsDialog()
    {
        InitializeComponent();

        // 底部“完成”大按钮已去掉，关闭改由右上角 X 负责；Esc 仍可关闭（ContentDialog 的
        // 默认 Esc 处理依赖 CloseButton，这里自己兜住，并标记 Handled 避免重复 Hide）。
        PreviewKeyDown += SettingsDialog_PreviewKeyDown;

        RemovedAppsList.ItemsSource = RemovedApps;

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

        var glass = !string.Equals(ui?.DockBackdrop, "Solid", StringComparison.OrdinalIgnoreCase);
        DockGlassRadio.IsChecked = glass;
        DockSolidRadio.IsChecked = !glass;
        DockClockToggle.IsOn = ui?.DockShowClock ?? true;
        _initializingDockOptions = false;

        UpdateNotificationsToggle.IsOn = ui?.UpdateNotifications ?? true;
        _initializingUpdateOptions = false;

        _selectedTheme = services?.Theme.Current ?? AppTheme.System;
        ApplyThemeToDialog(_selectedTheme);
        UpdateThemeSelection();

        if (services?.Updates is { } updates)
        {
            AppVersionText.Text = $"版本 {updates.CurrentVersion}";
            UpdateCheckStatusText.Text = $"当前版本 v{updates.CurrentVersion}";
        }

        CategoryList.SelectedIndex = 0;
        UpdateBusyState();
    }

    /// <summary>
    /// 打开设置对话框。关闭方式（完成 / Esc / 关闭）统一在 finally 中保存待落盘设置并退订目录事件。
    /// </summary>
    public static async Task ShowAsync(XamlRoot xamlRoot)
    {
        // 同一时刻只允许一个设置对话框：托盘/Dock 的“设置…”与启动台入口可能并发触发，
        // 第二个 ContentDialog.ShowAsync 会抛异常。
        if (Interlocked.Exchange(ref _isOpen, 1) == 1)
        {
            return;
        }

        SettingsDialog? dialog = null;
        UpdateInfo? pendingUpdate = null;
        try
        {
            dialog = new SettingsDialog { XamlRoot = xamlRoot };
            await dialog.InitializeAsync();
            await ((ContentDialog)dialog).ShowAsync();
            pendingUpdate = dialog.PendingUpdate;
        }
        finally
        {
            try
            {
                dialog?.PersistPendingEdits();
            }
            finally
            {
                dialog?.Cleanup();
                Volatile.Write(ref _isOpen, 0);
            }
        }

        // 手动检查发现新版本：设置对话框已关闭，再用同一个 XamlRoot 弹更新提示。
        if (pendingUpdate is not null && App.Services is not null)
        {
            await UpdateDialog.ShowAsync(xamlRoot, pendingUpdate, App.Services.Updates);
        }
    }

    private void CloseDialogButton_Click(object sender, RoutedEventArgs e) => Hide();

    private void SettingsDialog_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Hide();
        }
    }

    private async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        if (!_catalogChangedSubscribed)
        {
            App.CatalogChanged += OnCatalogChanged;
            _catalogChangedSubscribed = true;
        }

        RefreshManagementView();
        await LoadStartupStateAsync();
    }

    #region 左侧分类导航

    private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PageTitleText is null)
        {
            return;
        }

        ShowCategory(CategoryList.SelectedIndex);
    }

    private void ShowCategory(int index)
    {
        if (index < 0 || AppearancePanel is null)
        {
            return;
        }

        AppearancePanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        StartupDockPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        AppManagementPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        AboutPanel.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;

        switch (index)
        {
            case 0:
                PageTitleText.Text = "外观";
                PageSubtitleText.Text = "选择界面主题，切换后立即应用并保存。";
                break;
            case 1:
                PageTitleText.Text = "启动与 Dock";
                PageSubtitleText.Text = "设置启动方式、Dock 外观和开机自启。";
                break;
            case 2:
                PageTitleText.Text = "应用管理";
                PageSubtitleText.Text = "手动补充应用、刷新应用列表，并重新添加已移除的应用。";
                break;
            default:
                PageTitleText.Text = "关于与更新";
                PageSubtitleText.Text = "查看当前版本、访问官网并设置是否接收新版本通知。";
                break;
        }

        ContentScrollViewer.ChangeView(null, 0, null, true);
    }

    #endregion

    #region 外观与主题

    #region 关于与更新

    private void UpdateNotificationsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializingUpdateOptions)
        {
            return;
        }

        // 先固化 Dock 滑杆等待保存编辑，避免随后的 StoreChanged 把实时预览回退。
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
                PendingUpdate = info;
                UpdateCheckStatusText.Text = $"{result.Message} 关闭设置后将弹出更新提示。";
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

    #endregion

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
        ApplyThemeToDialog(theme);
        UpdateThemeSelection();
    }

    private void ApplyThemeToDialog(AppTheme theme)
    {
        var elementTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        // 设置窗口在 ContentDialog 的 Popup 中，单独同步 RequestedTheme 才能立即换肤。
        RequestedTheme = elementTheme;
        if (DialogRoot is not null)
        {
            DialogRoot.RequestedTheme = elementTheme;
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

    #endregion

    #region 启动与 Dock

    private void IconSizeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        var value = (int)Math.Round(e.NewValue);
        if (IconSizeValueText is not null)
        {
            IconSizeValueText.Text = $"{value} px";
        }

        if (!_initializingSliders && App.Dock?.ViewModel is { } dockVm && dockVm.IconSize != value)
        {
            dockVm.IconSize = value;
        }
    }

    private void SpacingSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        var value = (int)Math.Round(e.NewValue);
        if (SpacingValueText is not null)
        {
            SpacingValueText.Text = $"{value} px";
        }

        if (!_initializingSliders && App.Dock?.ViewModel is { } dockVm && dockVm.ItemSpacing != value)
        {
            dockVm.ItemSpacing = value;
        }
    }

    private void DockBackdrop_Checked(object sender, RoutedEventArgs e)
    {
        if (_initializingDockOptions)
        {
            return;
        }

        // 先实时切换 Dock 预览；具体落盘由 PersistPendingEdits 在切主题/管理操作/关闭时统一完成。
        if (App.Dock?.ViewModel is { } dockVm)
        {
            dockVm.DockGlass = DockGlassRadio.IsChecked == true;
        }

        // 立即持久化，避免后台目录刷新触发 StoreChanged 时把尚未保存的预览退回旧值。
        PersistPendingEdits();
    }

    private void DockClockToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializingDockOptions || DockClockToggle is null)
        {
            return;
        }

        if (App.Dock?.ViewModel is { } dockVm)
        {
            dockVm.DockShowClock = DockClockToggle.IsOn;
        }

        PersistPendingEdits();
    }

    private void UpdateSliderValueLabels()
    {
        IconSizeValueText.Text = $"{(int)Math.Round(IconSizeSlider.Value)} px";
        SpacingValueText.Text = $"{(int)Math.Round(SpacingSlider.Value)} px";
    }

    private async Task LoadStartupStateAsync()
    {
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
        }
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
        }
    }

    private void ShowStartupHint(string message)
    {
        StartupHint.Text = message;
        StartupHint.Visibility = Visibility.Visible;
    }

    private void HideStartupHint() => StartupHint.Visibility = Visibility.Collapsed;

    #endregion

    #region 应用管理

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
            AppSummaryText.Text = catalog is null ? "应用目录不可用" : $"共 {apps} 个应用";

            var scannedAt = catalog?.ScannedAt ?? 0;
            ScanTimeText.Text = scannedAt > 0
                ? $"上次扫描：{FormatScanTime(scannedAt)}"
                : "上次扫描：尚未扫描";

            var removed = _catalog?.GetRemovedApps() ?? Array.Empty<ScannedAppDto>();
            RemovedCountText.Text = $"已移除 {removed.Count} 个";
            RebuildRemovedList(removed);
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

    #endregion

    #region 保存与清理

    /// <summary>
    /// 把启动方式与 Dock 外观的待保存编辑写入 store；幂等，只有值变化时才写盘。
    /// 在切换主题、刷新/添加/恢复应用之前以及对话框关闭（完成 / Esc）时调用，
    /// 这样 App.StoreChanged 触发的 Dock 重载不会把实时预览回退成旧值。
    /// 主题和开机自启在操作时已即时落盘。
    /// </summary>
    private void PersistPendingEdits()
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
            var glass = DockGlassRadio?.IsChecked != false;
            var backdrop = glass ? "Acrylic" : "Solid";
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

                if (dockVm.DockGlass != glass)
                {
                    dockVm.DockGlass = glass;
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

    private void Cleanup()
    {
        if (_cleaned)
        {
            return;
        }

        _cleaned = true;
        if (_catalogChangedSubscribed)
        {
            App.CatalogChanged -= OnCatalogChanged;
            _catalogChangedSubscribed = false;
        }
    }

    #endregion
}
