using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon.Core;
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
    private DockTransparentBackdrop? _transparentBackdrop;
    private nint _hwnd;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _clockTimer;

    /// <summary>请求打开启动台（由 App 订阅）。</summary>
    public event Action? OpenLibraryRequested;

    // 布局常量（DIP）
    private const double RootPadH = 14;     // Dock 内容左右内边距
    private const double RootPadTop = 4;    // Dock 内容上内边距（保持紧凑）
    private const double RootPadBottom = 12; // Dock 内容下内边距（给 hover 横线留出清晰空间）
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
        _transparentBackdrop = new DockTransparentBackdrop();
        UpdateBackdrop();
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(DockViewModel.DockBackdropMode))
            {
                UpdateBackdrop();
            }
        };
        SetupWindow();
        StartClock();
        ViewModel.OpenLibraryRequested += () => OpenLibraryRequested?.Invoke();
        InitTrayMenu();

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

    // ===== hover 指示小横线（在磁贴下方滑动，替代原来的 hover 磁贴） =====

    private double _hoverIndicatorX;
    private bool _hoverIndicatorShown;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _hoverIndicatorHideTimer;
    private Storyboard? _hoverIndicatorSlideStoryboard;

    private void Tile_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Button button)
        {
            ShowHoverIndicator(button);
        }
    }

    private void Tile_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        ScheduleHideHoverIndicator();
    }

    private void ShowHoverIndicator(Button button)
    {
        try
        {
            _hoverIndicatorHideTimer?.Stop();

            var center = button.TransformToVisual(RootBorder)
                .TransformPoint(new Windows.Foundation.Point(button.ActualWidth / 2, 0));
            var x = center.X - ViewModel.HoverIndicatorWidth / 2;
            // 放在磁贴/图标下方留白区（底部内边距已加大），不再贴着图标下沿。
            var y = center.Y + button.ActualHeight + 4;
            var transform = HoverIndicatorTransform;

            if (!_hoverIndicatorShown)
            {
                _hoverIndicatorSlideStoryboard?.Stop();
                _hoverIndicatorX = x;
                transform.X = x;
                transform.Y = y;
                HoverIndicator.Opacity = 1;
                _hoverIndicatorShown = true;
                return;
            }

            transform.Y = y;
            var from = _hoverIndicatorX;
            if (Math.Abs(x - from) < 0.5)
            {
                return;
            }

            var animation = new DoubleAnimation
            {
                From = from,
                To = x,
                Duration = new Duration(TimeSpan.FromMilliseconds(220)),
                EnableDependentAnimation = true,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(animation, transform);
            Storyboard.SetTargetProperty(animation, "X");

            var storyboard = new Storyboard();
            storyboard.Children.Add(animation);
            _hoverIndicatorSlideStoryboard = storyboard;
            _hoverIndicatorX = x;
            storyboard.Begin();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Dock] hover indicator failed: {ex.Message}");
        }
    }

    private void ScheduleHideHoverIndicator()
    {
        var timer = _hoverIndicatorHideTimer ??= DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(220);
        timer.IsRepeating = false;
        timer.Tick -= OnHoverIndicatorHideTick;
        timer.Tick += OnHoverIndicatorHideTick;
        timer.Stop();
        timer.Start();
    }

    private void OnHoverIndicatorHideTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        _hoverIndicatorSlideStoryboard?.Stop();
        _hoverIndicatorShown = false;
        HoverIndicator.Opacity = 0;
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

    /// <summary>按当前背景材质切换元素级 SystemBackdrop：纯透明 → 透明画刷；通透玻璃/纯色 → 亚克力。</summary>
    private void UpdateBackdrop()
    {
        try
        {
            if (ViewModel.IsTransparent)
            {
                // 元素级 SystemBackdrop 的透明画刷只会露出窗口默认底板（黑色），
                // 要真正透到桌面需要把“窗口级” SystemBackdrop 设为透明 CompositionBrush。
                // 同时用 DwmEnableBlurBehindWindow 启用 DWM 玻璃合成路径（1x1 区域，不产生实际模糊），
                // 否则透明 brush 在 WinUI 3 窗口上仍会显示为黑色（WinUIEx TransparentTintBackdrop 同一做法）。
                if (BackdropElement.SystemBackdrop is not null)
                {
                    BackdropElement.SystemBackdrop = null;
                }

                if (!ReferenceEquals(SystemBackdrop, _transparentBackdrop))
                {
                    SystemBackdrop = _transparentBackdrop;
                }

                SetDwmTransparency(true);
            }
            else
            {
                if (SystemBackdrop is not null)
                {
                    SystemBackdrop = null;
                }

                if (_acrylicBackdrop is not null && !ReferenceEquals(BackdropElement.SystemBackdrop, _acrylicBackdrop))
                {
                    BackdropElement.SystemBackdrop = _acrylicBackdrop;
                }

                SetDwmTransparency(false);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Dock] backdrop switch failed: {ex.Message}");
        }
    }

    private void SetDwmTransparency(bool enabled)
    {
        try
        {
            var hwnd = _hwnd != nint.Zero ? _hwnd : WindowNative.GetWindowHandle(this);
            if (hwnd == nint.Zero)
            {
                return;
            }

            var blur = new NativeMethods.DWM_BLURBEHIND
            {
                dwFlags = NativeMethods.DWM_BB_ENABLE,
                fEnable = enabled ? 1 : 0
            };

            if (enabled)
            {
                var rgn = NativeMethods.CreateRectRgn(-2, -2, -1, -1);
                blur.dwFlags |= NativeMethods.DWM_BB_BLURREGION;
                blur.hRgnBlur = rgn;
                NativeMethods.DwmEnableBlurBehindWindow(hwnd, ref blur);
                if (rgn != nint.Zero)
                {
                    NativeMethods.DeleteObject(rgn);
                }
            }
            else
            {
                NativeMethods.DwmEnableBlurBehindWindow(hwnd, ref blur);
            }
        }
        catch
        {
            // 旧系统/受限会话不支持时忽略
        }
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

        // 磁贴（Button）边长 = 图标大小设置（TileSize），随「图标大小」滑杆动态变化。
        var tile = ViewModel.TileSize;
        var spacing = (double)ViewModel.ItemSpacing;
        var count = ViewModel.PinnedEntries.Count;

        // 内容宽度（DIP）：padding + 边框 + 时钟小组件 + 磁贴(图标+间距) + 分隔线 + 启动台按钮
        var clockDip = ViewModel.DockShowClock ? ClockBlockWidth : 0;
        var widthDip = 2 * RootPadH + 2 * RootBorderW
                     + clockDip
                     + count * (tile + spacing)
                     + (count > 0 ? SeparatorWidth : 0)
                     + (tile + 2 * LauncherMargin)
                     + (count == 0 ? HintEstimate : 0);

        // 高度（DIP）：图标 + 上下 padding + 边框 + 余量
        // 时钟两行约 35 DIP；图标较小时至少保留 44 DIP 内容高度，避免上下留白被时钟挤没。
        var contentHeightDip = Math.Max(tile, ViewModel.DockShowClock ? 44 : 0);
        var heightDip = contentHeightDip + RootPadTop + RootPadBottom + 2 * RootBorderW + 4;

        var scale = GetDpiScale();
        var widthPx = (int)Math.Ceiling(widthDip * scale);
        var heightPx = (int)Math.Ceiling(heightDip * scale);

        _appWindow.Resize(new Windows.Graphics.SizeInt32(widthPx, heightPx));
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
            _ = LaunchFromDockAsync(button, entry);
        }
    }

    /// <summary>
    /// Dock 磁贴启动：统一走 App.LaunchAppAsync（启动台内的提示由 MainPage 监听全局事件显示）。
    /// 启动台窗口不可见时，在被打的磁贴上方弹一个小提示，告诉用户是否启动成功。
    /// </summary>
    private async Task LaunchFromDockAsync(Button anchor, AppEntry entry)
    {
        var libraryVisible = App.IsLibraryVisible;
        var ok = await App.LaunchAppAsync(entry);
        if (!libraryVisible && !App.IsLibraryVisible)
        {
            // 启动会写使用记录 → DockViewModel 重载 PinnedEntries → 模板里的 Button 已被重建。
            // 因此先等 StoreChanged → DockViewModel 重载完成，再按 Id 找回当前磁贴按钮 ShowAt
            //（原来的 anchor 已不在可视树里，ShowAt 会抛异常）。
            await Task.Delay(80);
            var currentAnchor = FindDockTileAnchor(entry);
            if (currentAnchor is not null)
            {
                ShowDockLaunchToast(currentAnchor, entry, ok);
            }
        }
    }

    /// <summary>在 Dock 可视树里按条目 Id 找到当前磁贴按钮（模板重载后旧按钮实例会失效）。</summary>
    private Button? FindDockTileAnchor(AppEntry entry)
    {
        try
        {
            var pending = new Stack<DependencyObject>();
            pending.Push(RootBorder);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                var count = VisualTreeHelper.GetChildrenCount(node);
                for (var i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(node, i);
                    if (child is Button button && button.Tag is AppEntry candidate &&
                        (ReferenceEquals(candidate, entry) ||
                         string.Equals(candidate.Id, entry.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        return button;
                    }
                    pending.Push(child);
                }
            }
        }
        catch
        {
            // 忽略：回退到调用方传入的 anchor
        }

        return null;
    }

    private Flyout? _launchToastFlyout;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _launchToastTimer;

    private void ShowDockLaunchToast(Button anchor, AppEntry entry, bool success)
    {
        try
        {
            _launchToastTimer?.Stop();
            _launchToastFlyout?.Hide();

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new FontIcon
            {
                Glyph = success ? "\uE73E" : "\uE783",
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new TextBlock
            {
                Text = success ? $"已启动：{entry.DisplayName}" : $"启动失败：{entry.DisplayName}",
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 280
            });

            var flyout = new Flyout
            {
                Content = row,
                Placement = FlyoutPlacementMode.Top,
                // Dock 贴在工作区底部：允许浮出到窗口上方，否则会被夹回 Dock 窗口内部盖住磁贴。
                ShouldConstrainToRootBounds = false
            };
            flyout.ShowAt(anchor, new FlyoutShowOptions
            {
                Placement = FlyoutPlacementMode.Top,
                ShowMode = FlyoutShowMode.Transient
            });
            _launchToastFlyout = flyout;

            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(success ? 1800 : 3500);
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                flyout.Hide();
                if (ReferenceEquals(_launchToastFlyout, flyout))
                {
                    _launchToastFlyout = null;
                }
            };
            _launchToastTimer = timer;
            timer.Start();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Dock] launch toast failed: {ex.Message}");
        }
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

    private bool _trayMenuOpen;
    private bool _trayStartupEnabled;
    private bool _trayStartupKnown;

    /// <summary>
    /// 托盘右键菜单：
    /// H.NotifyIcon.WinUI 默认的 PopupMenu 模式会把 MenuFlyout 翻译成 Win32 原生菜单，
    /// 该路径只执行 MenuFlyoutItem.Command，不会触发 Click（导致原菜单项点了没反应）。
    /// 因此这里不用 ContextFlyout，而是 RightClickCommand → 自己构建 H.NotifyIcon.Core.PopupMenu。
    /// </summary>
    private void InitTrayMenu()
    {
        TrayIcon.RightClickCommand = new RelayCommand(ShowTrayMenu);
        App.StartupStateChanged += OnStartupStateChanged;
        _ = RefreshTrayStartupStateAsync();
    }

    private void OnStartupStateChanged() => _ = RefreshTrayStartupStateAsync();

    /// <summary>缓存开机自启状态，供下一次打开托盘菜单时显示勾选态。</summary>
    private async Task RefreshTrayStartupStateAsync()
    {
        try
        {
            var startup = await StartupController.CreateAsync();
            _trayStartupKnown = startup is not null;
            _trayStartupEnabled = startup?.IsEnabled == true;
        }
        catch
        {
            _trayStartupKnown = false;
            _trayStartupEnabled = false;
        }
    }

    private static PopupMenuItem CreateMenuItem(string text, Action onClick)
    {
        var item = new PopupMenuItem { Text = text };
        item.Click += (_, _) => onClick();
        return item;
    }

    private async void ShowTrayMenu()
    {
        if (_trayMenuOpen)
        {
            return;
        }

        _trayMenuOpen = true;
        try
        {
            // 设置页可能在独立启动台进程中改了开机自启，打开托盘前直接读最新状态。
            await RefreshTrayStartupStateAsync();
            NativeMethods.GetCursorPos(out var cursor);

            var menu = new PopupMenu();
            menu.Items.Add(CreateMenuItem("打开启动台", () => OpenLibraryRequested?.Invoke()));
            menu.Items.Add(CreateMenuItem(_dockVisible ? "隐藏 Dock" : "显示 Dock", ToggleDockVisibility));
            menu.Items.Add(new PopupMenuSeparator());

            var startupItem = new PopupMenuItem
            {
                Text = "开机自动启动",
                Checked = _trayStartupEnabled,
                Enabled = _trayStartupKnown
            };
            startupItem.Click += (_, _) => _ = ToggleStartupFromTrayAsync();
            menu.Items.Add(startupItem);

            menu.Items.Add(new PopupMenuSeparator());
            menu.Items.Add(CreateMenuItem("设置…", () => App.ShowSettings()));
            menu.Items.Add(new PopupMenuSeparator());
            menu.Items.Add(CreateMenuItem("退出 Mountain", App.ExitApp));

            // Show 内部调用 TrackPopupMenuEx（同步阻塞到菜单关闭），选中项的 Click 会在返回后执行。
            menu.Show(TrayIcon.TrayIcon.WindowHandle, cursor.X, cursor.Y);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Tray] menu failed: {ex.Message}");
        }
        finally
        {
            _trayMenuOpen = false;
        }
    }

    private void ToggleDockVisibility()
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

    private async Task ToggleStartupFromTrayAsync()
    {
        try
        {
            var startup = await StartupController.CreateAsync();
            if (startup is null)
            {
                _trayStartupKnown = false;
                return;
            }

            // 原生菜单的勾选态是打开菜单那一刻的状态：已勾选 → 本次点击 = 关闭，反之 = 开启。
            if (_trayStartupEnabled)
            {
                startup.Disable();
                _trayStartupEnabled = false;
            }
            else
            {
                var state = await startup.RequestEnableAsync();
                _trayStartupEnabled = state == StartupState.Enabled;
            }
        }
        catch
        {
            // 读取真实状态覆盖本地猜测
        }
        finally
        {
            await RefreshTrayStartupStateAsync();
            App.NotifyStartupStateChanged();
        }
    }

    private void DockOpenLibrary_Click(object sender, RoutedEventArgs e) =>
        OpenLibraryRequested?.Invoke();

    private void DockHide_Click(object sender, RoutedEventArgs e) => HideDock();

    /// <summary>托盘「设置…」与 Dock 右键「Dock 设置…」：在主窗口右侧直接显示设置页。</summary>
    private void TrayDockSettings_Click(object sender, RoutedEventArgs e) => App.ShowSettings("dock");

    #endregion
}
