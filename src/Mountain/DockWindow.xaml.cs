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
    private nint _hwnd;

    /// <summary>请求打开启动台（由 App 订阅）。</summary>
    public event Action? OpenLibraryRequested;

    // 布局常量（DIP）
    private const double RootPadH = 10;     // RootBorder 左右 padding
    private const double RootPadV = 8;      // RootBorder 上下 padding
    private const double RootBorderW = 1;   // RootBorder 边框
    private const double SeparatorWidth = 1 + 2 * 2; // 1px 线 + 左右 margin 2
    private const double LauncherMargin = 4; // 启动台按钮左右 margin
    private const double HintEstimate = 150; // 空状态提示文字估计宽度
    private const int BottomMargin = 12;     // 距工作区底部（DIP）

    public DockWindow()
    {
        InitializeComponent();
        SetupWindow();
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

    #region 拖拽移动

    private bool _dragCandidate;
    private bool _dragging;
    private bool _userMoved; // 用户手动拖过：之后重算尺寸时不再自动回到底部居中
    private uint _dragPointerId;
    private NativeMethods.POINT _dragStartCursor;
    private Windows.Graphics.PointInt32 _dragStartWindowPos;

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
            _dragCandidate = false;
            _dragging = false;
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
            RootBorder.CapturePointer(e.Pointer); // 抢占指针，按钮不再触发 Click
        }

        // 物理像素直接加减（AppWindow.Position/Move 都是物理像素）
        _appWindow.Move(new Windows.Graphics.PointInt32(
            _dragStartWindowPos.X + dx, _dragStartWindowPos.Y + dy));
    }

    private void OnDockPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragCandidate || e.Pointer.PointerId != _dragPointerId)
        {
            return;
        }
        if (_dragging)
        {
            RootBorder.ReleasePointerCapture(e.Pointer);
        }
        _dragCandidate = false;
        _dragging = false;
    }

    #endregion

    /// <summary>应用主题（ElementTheme）：Dock 根元素切换主题。</summary>
    public void ApplyTheme(ElementTheme theme) => RootBorder.RequestedTheme = theme;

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

        // 内容宽度（DIP）：padding + 边框 + 磁贴(图标+间距) + 分隔线 + 启动台按钮
        var widthDip = 2 * RootPadH + 2 * RootBorderW
                     + count * (icon + spacing)
                     + (count > 0 ? SeparatorWidth : 0)
                     + (icon + 2 * LauncherMargin)
                     + (count == 0 ? HintEstimate : 0);

        // 高度（DIP）：图标 + 上下 padding + 边框 + 余量
        var heightDip = icon + 2 * RootPadV + 2 * RootBorderW + 4;

        var scale = GetDpiScale();
        var widthPx = (int)Math.Ceiling(widthDip * scale);
        var heightPx = (int)Math.Ceiling(heightDip * scale);

        _appWindow.Resize(new Windows.Graphics.SizeInt32(widthPx, heightPx));
        // 用户手动拖过 Dock 后就不再强制回到底部居中
        if (!_userMoved)
        {
            PositionAtBottomCenter(widthPx, heightPx, scale);
        }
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
        System.Diagnostics.Debug.WriteLine($"[Dock launch] {entry.DisplayName}");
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

    private void DockOpenLibrary_Click(object sender, RoutedEventArgs e) =>
        OpenLibraryRequested?.Invoke();

    private void DockHide_Click(object sender, RoutedEventArgs e) => HideDock();

    private async void TrayDockSettings_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.BeginEditAppearance();

        var iconSlider = new Slider
        {
            Minimum = 28, Maximum = 64, StepFrequency = 2,
            Value = ViewModel.IconSize,
            Header = "图标大小",
            TickFrequency = 4
        };
        var spacingSlider = new Slider
        {
            Minimum = 0, Maximum = 24, StepFrequency = 2,
            Value = ViewModel.ItemSpacing,
            Header = "图标间距",
            TickFrequency = 4
        };

        iconSlider.ValueChanged += (_, args) => ViewModel.IconSize = (int)args.NewValue;
        spacingSlider.ValueChanged += (_, args) => ViewModel.ItemSpacing = (int)args.NewValue;

        var panel = new StackPanel { Spacing = 16 };
        panel.Children.Add(iconSlider);
        panel.Children.Add(spacingSlider);

        // 对话框挂到启动台窗口的 XamlRoot（Dock 窗口只有百来像素高，对话框会被裁掉）
        var dialogRoot = (App.Window?.Content as FrameworkElement)?.XamlRoot ?? RootBorder.XamlRoot;
        var dialog = new ContentDialog
        {
            Title = "Dock 设置",
            Content = panel,
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = dialogRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.SaveAppearance();
        }
        else
        {
            // 取消：还原到编辑前的值
            ViewModel.IconSize = (int)ViewModel.IconSizeDraft;
            ViewModel.ItemSpacing = (int)ViewModel.ItemSpacingDraft;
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
