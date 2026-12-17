using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mountain.Models;
using Mountain.Services;
using Mountain.ViewModels;
using WinRT.Interop;

namespace Mountain;

/// <summary>
/// 桌面常驻 Dock：无边框、透明、不抢焦点、智能置顶、宽度随内容自适应。
/// </summary>
public sealed partial class DockWindow : Window
{
    public DockViewModel ViewModel { get; } = new();

    private AppWindow? _appWindow;
    private DockLayoutService? _layoutService;

    /// <summary>请求打开启动台（由 App 订阅）。</summary>
    public event Action? OpenLibraryRequested;

    public DockWindow()
    {
        InitializeComponent();
        SetupWindow();
        ViewModel.OpenLibraryRequested += () => OpenLibraryRequested?.Invoke();
        ViewModel.LaunchRequested += OnLaunch;

        // 内容测量完成后再贴合尺寸与定位，避免初始化时序导致显示不全
        RootBorder.Loaded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            FitToContent();
            PositionAtBottomCenter((int)Math.Ceiling(RootBorder.ActualWidth) + 8);
        });
    }

    private void SetupWindow()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            // 完全去掉边框和标题栏，Dock 是纯无装饰浮层
            presenter.SetBorderAndTitleBar(false, false);
        }

        _appWindow.Title = "Mountain Dock";

        // 先给一个合理初始尺寸，避免内容尚未测量时窗口为 0 大小而不可见
        _appWindow.Resize(new Windows.Graphics.SizeInt32(480, 64));

        // 智能置顶 / 跳过任务栏 / 不抢焦点
        _layoutService = new DockLayoutService(hwnd);
        _layoutService.Start();

        PositionAtBottomCenter(480);

        // 内容测量完成后按真实宽度自适应并重新居中
        RootBorder.SizeChanged += (_, _) =>
        {
            if (FitToContent())
            {
                PositionAtBottomCenter((int)Math.Ceiling(RootBorder.ActualWidth) + 4);
            }
        };
        FitToContent();
    }

    /// <summary>把 Dock 放到主显示器工作区底部居中。</summary>
    private void PositionAtBottomCenter(int windowWidth)
    {
        var displayArea = DisplayArea.GetFromWindowId(
            Microsoft.UI.Win32Interop.GetWindowIdFromWindow(
                WindowNative.GetWindowHandle(this)),
            DisplayAreaFallback.Primary);

        var work = displayArea.WorkArea;
        const int marginBottom = 16;
        var x = work.X + (work.Width - windowWidth) / 2;
        var y = work.Y + work.Height - 64 - marginBottom;
        _appWindow?.Move(new Windows.Graphics.PointInt32(x, y));
    }

    /// <summary>窗口尺寸贴合内容宽度（磁贴增减时自适应）。返回是否成功 resize。</summary>
    private bool FitToContent()
    {
        if (_appWindow is null)
        {
            return false;
        }

        var width = (int)Math.Ceiling(RootBorder.ActualWidth) + 4;
        var height = (int)Math.Ceiling(RootBorder.ActualHeight) + 4;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        _appWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        return true;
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
        // 后端阶段替换为 LaunchService；此处与启动台保持一致，仅占位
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

    #region 托盘菜单

    private void TrayOpenLibrary_Click(object sender, RoutedEventArgs e) =>
        OpenLibraryRequested?.Invoke();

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
