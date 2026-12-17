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

        // 数据加载完成后按实际固定项数量重算尺寸（构造时 store 可能尚未加载完）
        RootBorder.Loaded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            var w = ComputeDockWidth();
            _appWindow?.Resize(new Windows.Graphics.SizeInt32(w, 72));
            PositionAtBottomCenter(w);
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
            // 不调用 SetBorderAndTitleBar(false,false)：那会让 WinUI 不合成客户区背景，
            // 导致整个 Dock 透明只剩图标。保留边框，用 ExtendsContentIntoTitleBar 隐藏标题栏。
        }

        _appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        _appWindow.Title = "Mountain Dock";

        // 窗口宽度由固定项数量决定，不用 ActualWidth 反推（会形成
        // "窗口小→内容被裁→读到小尺寸→窗口更小"的死循环，磁贴被裁光只剩一个按钮）
        var width = ComputeDockWidth();
        _appWindow.Resize(new Windows.Graphics.SizeInt32(width, 72));

        // 智能置顶 / 跳过任务栏 / 不抢焦点
        _layoutService = new DockLayoutService(hwnd);
        _layoutService.Start();

        PositionAtBottomCenter(width);

        // 固定项数量变化时（用户固定/取消）重新计算窗口宽度
        ViewModel.PinnedEntries.CollectionChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                var w = ComputeDockWidth();
                _appWindow.Resize(new Windows.Graphics.SizeInt32(w, 72));
                PositionAtBottomCenter(w);
            });
    }

    /// <summary>每个磁贴 48px + 分隔线/按钮/边距，按固定项数量算出窗口宽度。</summary>
    private int ComputeDockWidth()
    {
        const int tileWidth = 48;
        const int openButton = 52;
        const int padding = 24;
        return padding + ViewModel.PinnedEntries.Count * tileWidth + openButton;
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
