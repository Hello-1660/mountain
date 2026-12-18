using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Mountain.Interop;
using Mountain.Models;
using Mountain.Services;
using Mountain.ViewModels;
using WinRT.Interop;

namespace Mountain;

/// <summary>
/// 桌面常驻 Dock：无边框、半透明 Acrylic、不抢焦点、常驻置顶（全屏自动让位）。
/// 尺寸按 Dock 设置（图标大小/间距）动态计算。
/// </summary>
public sealed partial class DockWindow : Window
{
    public DockViewModel ViewModel { get; } = new();

    private AppWindow? _appWindow;
    private DockLayoutService? _layoutService;
    private DockAcrylicBackdrop? _acrylicBackdrop;
    private nint _hwnd;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _clockTimer;

    /// <summary>请求打开启动台（由 App 订阅）。</summary>
    public event Action? OpenLibraryRequested;

    // 布局常量（DIP）
    private const double DockCornerRadius = 16; // Dock 外轮廓圆角；须与 XAML 资源 DockCornerRadius 一致
    private const double RootPadH = 14;     // Dock 内容左右内边距
    private const double RootPadV = 11;     // Dock 内容上下内边距
    private const double RootBorderW = 0;   // 无边框（原 1px 亮边白线已去掉）
    private const double SeparatorWidth = 1 + 2 * 2; // 1px 线 + 左右 margin 2
    private const double LauncherMargin = 4; // 启动台按钮左右 margin
    private const double HintEstimate = 172; // 空状态提示文字估计宽度（中文 12px 实测约 154 + 左右 margin 8，留余量）
    private const double ClockBlockWidth = 100 + 10 + 1 + 10; // 时钟 100 + 右 margin 10 + 分隔线 1+10
    private const int BottomMargin = 14;     // 距工作区底部（DIP）

    public DockWindow()
    {
        InitializeComponent();
        // Dock 永不激活（WS_EX_NOACTIVATE）：默认 DesktopAcrylicBackdrop 会退化为 #2C2C2C，
        // 必须用自定义背景强制 IsInputActive=true 才会得到真实 DWM 亚克力模糊。
        // 亚克力挂在视觉树里的 SystemBackdropElement 上（元素级圆角裁剪），不再设 Window.SystemBackdrop：
        // 窗口级底板由 DWM 按整窗矩形绘制，SetWindowRgn 裁不到它，圆角外会漏出矩形底板。
        _acrylicBackdrop = new DockAcrylicBackdrop();
        BackdropElement.SystemBackdrop = _acrylicBackdrop;
        SetupWindow();
        StartClock();
        ViewModel.OpenLibraryRequested += () => OpenLibraryRequested?.Invoke();
        ViewModel.LaunchRequested += OnLaunch;

        // 设置变化 / 固定项变化 → 重算窗口尺寸
        ViewModel.LayoutRefreshRequested += () => DispatcherQueue.TryEnqueue(ApplyDockSize);
        ViewModel.PinnedEntries.CollectionChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(ApplyDockSize);
        RootBorder.Loaded += (_, _) => DispatcherQueue.TryEnqueue(ApplyDockSize);

        // 拖拽移动 Dock：按住任意位置拖动超过阈值即移动窗口
        RootBorder.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler(OnDockPointerPressed), true);
        RootBorder.AddHandler(UIElement.PointerMovedEvent,
            new PointerEventHandler(OnDockPointerMoved), true);
        RootBorder.AddHandler(UIElement.PointerReleasedEvent,
            new PointerEventHandler(OnDockPointerReleased), true);
        RootBorder.AddHandler(UIElement.PointerCaptureLostEvent,
            new PointerEventHandler(OnDockPointerReleased), true);
    }

    private readonly string[] _weekdayNames = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };

    /// <summary>Dock 时钟小组件：每 10 秒刷新一次，纯本地计算，无额外进程/网络。</summary>
    private void StartClock()
    {
        UpdateClock();
        _clockTimer = DispatcherQueue.CreateTimer();
        _clockTimer.Interval = TimeSpan.FromSeconds(10);
        _clockTimer.IsRepeating = true;
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        ClockTimeText.Text = now.ToString("HH:mm");
        ClockDateText.Text = $"{now.Month}月{now.Day}日 {_weekdayNames[(int)now.DayOfWeek]}";
    }

    #region 拖拽移动

    private bool _dragCandidate;
    private bool _dragging;
    private bool _userMoved; // 有手动位置（拖动或从 store 恢复）：不自动回到底部居中
    private uint _dragPointerId;
    private NativeMethods.POINT _dragStartCursor;
    private Windows.Graphics.PointInt32 _dragStartWindowPos;
    private Windows.Graphics.PointInt32? _pendingPosition; // 本次拖动/恢复到的位置（物理像素）

    private void OnDockPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_appWindow is null || !e.GetCurrentPoint(RootBorder).Properties.IsLeftButtonPressed)
        {
            return;
        }

        NativeMethods.GetCursorPos(out _dragStartCursor);
        _dragStartWindowPos = _appWindow.Position;
        _dragPointerId = e.Pointer.PointerId;
        _dragCandidate = true;
        _dragging = false;
    }

    private void OnDockPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragCandidate || _appWindow is null || e.Pointer.PointerId != _dragPointerId)
        {
            return;
        }

        if (!e.GetCurrentPoint(RootBorder).Properties.IsLeftButtonPressed)
        {
            // 松手时可能先来一个 left=False 的 PointerMoved，随后才是 PointerReleased。
            // 这里绝不能清 _dragging/_dragCandidate，否则 Released 里不会再 SavePosition（重启位置丢失）。
            return;
        }

        NativeMethods.GetCursorPos(out var cursor);
        var dx = cursor.X - _dragStartCursor.X;
        var dy = cursor.Y - _dragStartCursor.Y;

        if (!_dragging)
        {
            // 位移超过阈值才开始拖拽，避免影响图标单击
            if (Math.Abs(dx) < 4 && Math.Abs(dy) < 4)
            {
                return;
            }
            _dragging = true;
            _userMoved = true;
            RootBorder.CapturePointer(e.Pointer); // 尝试抢占指针（按钮已捕获时可能返回 false，仍靠按钮捕获的冒泡事件）
        }

        // 物理像素直接加减（AppWindow.Position/Move 都是物理像素）
        var pos = new Windows.Graphics.PointInt32(
            _dragStartWindowPos.X + dx, _dragStartWindowPos.Y + dy);
        _pendingPosition = pos;
        _appWindow.Move(pos);
    }

    private void OnDockPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragCandidate || e.Pointer.PointerId != _dragPointerId)
        {
            return;
        }
        var wasDragging = _dragging;
        if (_dragging)
        {
            RootBorder.ReleasePointerCapture(e.Pointer);
        }
        _dragCandidate = false;
        _dragging = false;

        // 拖拽结束：把位置持久化，下次启动直接恢复
        if (wasDragging)
        {
            SavePosition();
        }
    }

    /// <summary>把当前窗口位置写入 store.json（下次启动恢复）。</summary>
    private void SavePosition()
    {
        if (_appWindow is null || App.Services is null)
        {
            return;
        }

        var pos = _appWindow.Position;
        var store = App.Services.Store.LoadStore();
        store.Ui.DockX = pos.X;
        store.Ui.DockY = pos.Y;
        App.Services.Store.SaveStore(store);
    }

    /// <summary>从 store 恢复上次保存的位置（边界夹紧到工作区；无保存则返回 null）。</summary>
    private Windows.Graphics.PointInt32? LoadSavedPosition()
    {
        var ui = App.Services?.Store.LoadStore().Ui;
        if (ui is null || ui.DockX < 0 || ui.DockY < 0)
        {
            return null;
        }
        return new Windows.Graphics.PointInt32(ui.DockX, ui.DockY);
    }

    #endregion

    /// <summary>应用主题（ElementTheme）：Dock 根元素切换主题。</summary>
    public void ApplyTheme(ElementTheme theme)
    {
        RootBorder.RequestedTheme = theme;
        _acrylicBackdrop?.SetTheme(theme);
    }

    private void SetupWindow()
    {
        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(false, false);
        }

        _appWindow.Title = string.Empty;

        // 去掉 GDI 的 WS_BORDER / WS_DLGFRAME 等边框样式（那圈 1px 白线的来源）
        var style = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_STYLE);
        style &= ~(NativeMethods.WS_BORDER | NativeMethods.WS_DLGFRAME
                   | NativeMethods.WS_CAPTION | NativeMethods.WS_THICKFRAME);
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_STYLE, style);

        // 去掉 DWM 边框颜色（DWMWA_BORDER_COLOR = COLOR_NONE，Win11 22000+）
        try
        {
            var none = NativeMethods.DWMWA_COLOR_NONE;
            NativeMethods.DwmSetWindowAttribute(
                _hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref none, sizeof(int));
        }
        catch
        {
            // 旧系统不支持该属性时忽略
        }

        // 关掉 DWM 给顶层窗口画的系统圆角 + 投影：DWMWCP_DONOTROUND 会让 DWM 连窗口阴影一起停掉
        // （之前那圈按窗口矩形铺的暗色阴影就是它画的，圆角玻璃外会露出“突出”的暗边）。
        // Dock 的圆角/玻璃全部由 XAML + 元素级 SystemBackdropElement 自己画，不需要 DWM 再画。
        try
        {
            var corner = NativeMethods.DWMWCP_DONOTROUND;
            NativeMethods.DwmSetWindowAttribute(
                _hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        }
        catch
        {
            // 旧系统不支持该属性时忽略
        }

        // 恢复上次拖动保存的位置
        _pendingPosition = LoadSavedPosition();
        _userMoved = _pendingPosition is not null;

        // 智能置顶 / 跳过任务栏 / 不抢焦点
        _layoutService = new DockLayoutService(_hwnd);
        _layoutService.Start();

        ApplyDockSize();
    }

    /// <summary>
    /// 按当前图标大小/间距/数量，用 DIP 算出窗口尺寸，再换算成物理像素应用。
    /// （AppWindow.Resize/Move 与 DisplayArea.WorkArea 均为物理像素，必须乘 DPI 缩放）
    /// </summary>
    private void ApplyDockSize()
    {
        if (_appWindow is null)
        {
            return;
        }

        var icon = (double)ViewModel.IconSize;
        var spacing = (double)ViewModel.ItemSpacing;
        var count = ViewModel.PinnedEntries.Count;

        // 内容宽度（DIP）：padding + 边框 + 时钟小组件 + 磁贴(图标+间距) + 分隔线 + 启动台按钮
        var clockDip = ViewModel.DockShowClock ? ClockBlockWidth : 0;
        var widthDip = 2 * RootPadH + 2 * RootBorderW
                     + clockDip
                     + count * (icon + spacing)
                     + (count > 0 ? SeparatorWidth : 0)
                     + (icon + 2 * LauncherMargin)
                     + (count == 0 ? HintEstimate : 0);

        // 高度（DIP）：图标 + 上下 padding + 边框 + 余量
        // 时钟两行约 35 DIP；图标较小时至少保留 44 DIP 内容高度，避免上下留白被时钟挤没。
        var contentHeightDip = Math.Max(icon, ViewModel.DockShowClock ? 44 : 0);
        var heightDip = contentHeightDip + 2 * RootPadV + 2 * RootBorderW + 4;

        var scale = GetDpiScale();
        var widthPx = (int)Math.Ceiling(widthDip * scale);
        var heightPx = (int)Math.Ceiling(heightDip * scale);

        _appWindow.Resize(new Windows.Graphics.SizeInt32(widthPx, heightPx));
        ApplyWindowShape(widthPx, heightPx);
        if (_userMoved && _pendingPosition is { } pos)
        {
            // 有手动位置（本次拖动或上次保存）：保持在原位，仅夹紧到工作区内
            MoveClamped(pos, widthPx, heightPx);
        }
        else
        {
            PositionAtBottomCenter(widthPx, heightPx, scale);
        }
    }

    /// <summary>
    /// 用窗口区域裁出与 Dock 玻璃一致的圆角（DockCornerRadius）。
    /// 亚克力本身已改由元素级 SystemBackdropElement 裁剪；这里再兜住窗口默认底板/回退纯色底，
    /// 避免它们在玻璃圆角外露出一圈矩形边（用户反馈的黑框）。
    /// </summary>
    private void ApplyWindowShape(int widthPx, int heightPx)
    {
        if (_hwnd == nint.Zero || widthPx <= 0 || heightPx <= 0)
        {
            return;
        }

        var radiusPx = (int)Math.Round(DockCornerRadius * GetDpiScale());
        var rgn = NativeMethods.CreateRoundRectRgn(0, 0, widthPx + 1, heightPx + 1,
            radiusPx * 2, radiusPx * 2);
        if (rgn != nint.Zero)
        {
            // SetWindowRgn 成功后区域归系统所有，不能再 DeleteObject。
            NativeMethods.SetWindowRgn(_hwnd, rgn, true);
        }
    }

    /// <summary>移动到指定物理像素位置，并夹紧在当前显示器工作区内（防拖丢）。</summary>
    private void MoveClamped(Windows.Graphics.PointInt32 pos, int widthPx, int heightPx)
    {
        var displayArea = DisplayArea.GetFromPoint(
            new Windows.Graphics.PointInt32(pos.X + widthPx / 2, pos.Y + heightPx / 2),
            DisplayAreaFallback.Primary);
        var work = displayArea.WorkArea;
        var x = Math.Clamp(pos.X, work.X, Math.Max(work.X, work.X + work.Width - widthPx));
        var y = Math.Clamp(pos.Y, work.Y, Math.Max(work.Y, work.Y + work.Height - heightPx));
        _appWindow?.Move(new Windows.Graphics.PointInt32(x, y));
    }

    private double GetDpiScale()
    {
        var dpi = NativeMethods.GetDpiForWindow(_hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    /// <summary>把 Dock 放到主显示器工作区底部居中（坐标均用物理像素）。</summary>
    private void PositionAtBottomCenter(int widthPx, int heightPx, double scale)
    {
        var displayArea = DisplayArea.GetFromWindowId(
            Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd),
            DisplayAreaFallback.Primary);

        var work = displayArea.WorkArea;
        var margin = (int)Math.Round(BottomMargin * scale);
        var x = work.X + (work.Width - widthPx) / 2;
        var y = work.Y + work.Height - heightPx - margin;
        _appWindow?.Move(new Windows.Graphics.PointInt32(x, y));
    }

    private void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is AppEntry entry)
        {
            ViewModel.LaunchCommand.Execute(entry);
        }
    }

    private void OnLaunch(AppEntry entry)
    {
        // 真正调用启动服务（此前只打了日志，点了没反应）
        App.Services?.Launch.Launch(entry);
    }

    private bool _dockVisible = true;

    public void ShowDock()
    {
        _appWindow?.Show();
        _dockVisible = true;
    }

    public void HideDock()
    {
        _appWindow?.Hide();
        _dockVisible = false;
    }

    #region 托盘 / Dock 右键菜单

    private void TrayOpenLibrary_Click(object sender, RoutedEventArgs e) =>
        OpenLibraryRequested?.Invoke();

    /// <summary>托盘菜单展开前同步「开机自动启动」勾选状态。</summary>
    private async void TrayMenu_Opening(object sender, object e)
    {
        try
        {
            var startup = await StartupController.CreateAsync();
            TrayAutoStartToggle.IsChecked = startup?.IsEnabled == true;
            TrayAutoStartToggle.IsEnabled = startup is not null;
        }
        catch
        {
            TrayAutoStartToggle.IsChecked = false;
            TrayAutoStartToggle.IsEnabled = false;
        }
    }

    private async void TrayAutoStart_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var startup = await StartupController.CreateAsync();
            if (startup is null)
            {
                TrayAutoStartToggle.IsChecked = false;
                TrayAutoStartToggle.IsEnabled = false;
                return;
            }

            if (TrayAutoStartToggle.IsChecked)
            {
                var state = await startup.RequestEnableAsync();
                TrayAutoStartToggle.IsChecked = state == StartupState.Enabled;
            }
            else
            {
                startup.Disable();
            }
        }
        catch
        {
            TrayAutoStartToggle.IsChecked = false;
        }
    }

    private void DockOpenLibrary_Click(object sender, RoutedEventArgs e) =>
        OpenLibraryRequested?.Invoke();

    private void DockHide_Click(object sender, RoutedEventArgs e) => HideDock();

    private async void TrayDockSettings_Click(object sender, RoutedEventArgs e)
    {
        // 对话框挂到启动台窗口的 XamlRoot（Dock 窗口只有百来像素高，对话框会被裁掉）。
        // 无论启动台是首次打开还是已被隐藏，都先确保窗口显示；隐藏窗口的 XamlRoot
        // 仍然非空，直接弹 ContentDialog 会出现在不可见的位置。
        App.ShowLibrary();

        XamlRoot? dialogRoot = null;
        for (var i = 0; i < 20; i++)
        {
            dialogRoot = (App.Window?.Content as FrameworkElement)?.XamlRoot;
            if (dialogRoot is not null)
            {
                break;
            }
            await Task.Delay(50);
        }

        if (dialogRoot is not null)
        {
            await SettingsDialog.ShowAsync(dialogRoot);
        }
    }

    private void TrayToggleDock_Click(object sender, RoutedEventArgs e)
    {
        if (_dockVisible)
        {
            HideDock();
        }
        else
        {
            ShowDock();
        }
    }

    private void TrayExit_Click(object sender, RoutedEventArgs e) => App.ExitApp();

    #endregion
}
