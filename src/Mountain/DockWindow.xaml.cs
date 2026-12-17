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

        // 外观/数据变化时重算窗口尺寸（构造时 store 可能尚未加载完）
        ViewModel.LayoutRefreshRequested += ApplyDockSize;
        ViewModel.PinnedEntries.CollectionChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(ApplyDockSize);
        RootBorder.Loaded += (_, _) => DispatcherQueue.TryEnqueue(ApplyDockSize);
    }

    /// <summary>按当前图标大小和间距，动态计算并应用 Dock 窗口尺寸，留足余量防止图标被裁剪。</summary>
    private void ApplyDockSize()
    {
        if (_appWindow is null)
        {
            return;
        }

        var icon = ViewModel.IconSize;
        var spacing = ViewModel.ItemSpacing;
        var count = ViewModel.PinnedEntries.Count;

        // 高度 = 图标 + 上下 padding(12) + 边框(2) + 余量(6)，确保内容完整显示不被裁
        var height = icon + 20;
        // 宽度 = 左右 padding(16) + 磁贴数×(图标+间距) + 分隔线区(5) + 启动按钮(图标+8)
        var width = 16 + count * (icon + spacing) + 5 + (icon + 8)
                    + (count == 0 ? 140 : 0); // 空状态提示额外宽度

        _appWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        PositionAtBottomCenter(width, height);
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
            // 真正去掉边框和标题栏（含关闭按钮）。之前透明问题是 WS_EX_LAYERED 和
            // 尺寸死循环导致的，都已修复，现在可以安全地完全无边框。
            presenter.SetBorderAndTitleBar(false, false);
        }

        _appWindow.Title = string.Empty;

        // 初始尺寸（Loaded 后 ApplyDockSize 会按真实设置重算）
        ApplyDockSize();

        // 智能置顶 / 跳过任务栏 / 不抢焦点
        _layoutService = new DockLayoutService(hwnd);
        _layoutService.Start();
    }

    /// <summary>把 Dock 放到主显示器工作区底部居中。</summary>
    private void PositionAtBottomCenter(int windowWidth, int windowHeight)
    {
        var displayArea = DisplayArea.GetFromWindowId(
            Microsoft.UI.Win32Interop.GetWindowIdFromWindow(
                WindowNative.GetWindowHandle(this)),
            DisplayAreaFallback.Primary);

        var work = displayArea.WorkArea;
        const int marginBottom = 16;
        var x = work.X + (work.Width - windowWidth) / 2;
        var y = work.Y + work.Height - windowHeight - marginBottom;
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

        // 实时预览：拖动即应用到 Dock
        iconSlider.ValueChanged += (_, args) =>
        {
            ViewModel.IconSize = (int)args.NewValue;
        };
        spacingSlider.ValueChanged += (_, args) =>
        {
            ViewModel.ItemSpacing = (int)args.NewValue;
        };

        var panel = new StackPanel { Spacing = 16 };
        panel.Children.Add(iconSlider);
        panel.Children.Add(spacingSlider);

        var dialog = new ContentDialog
        {
            Title = "Dock 设置",
            Content = panel,
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootBorder.XamlRoot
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
