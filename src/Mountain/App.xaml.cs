using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Mountain.Services;
using Windows.Graphics;

namespace Mountain;

/// <summary>
/// 应用入口：常驻 Dock + 可唤出的启动台 + 托盘 + 全局热键。
/// 启动台只隐藏不销毁；登录自启时只显示 Dock。
/// </summary>
public partial class App : Application
{
    private static App? _instance;

    /// <summary>启动台窗口（按需显示/隐藏，不销毁）。</summary>
    public static Window Window { get; private set; } = null!;

    /// <summary>Dock 窗口（常驻）。</summary>
    public static DockWindow Dock { get; private set; } = null!;

    public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

    /// <summary>全局服务容器（存储/扫描/启动/图标/监听/主题）。</summary>
    public static AppServices Services { get; private set; } = null!;

    /// <summary>应用目录扫描完成后触发，ViewModel 据此刷新数据。</summary>
    public static event Action? CatalogChanged;

    /// <summary>存储数据变化后触发（UI 线程），Dock/启动台据此刷新。</summary>
    public static event Action? StoreChanged;

    public static nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(Window);

    private HotkeyService? _hotkeyService;
    private static bool _exiting;

    // 启动台位置持久化
    private static bool _launcherRestored;
    private static DispatcherQueueTimer? _launcherSaveTimer;

    public App()
    {
        _instance = this;
        InitializeComponent();

        // 开发期：把未处理异常写到 crash.log，便于定位崩溃
        UnhandledException += (_, e) =>
        {
            try
            {
                var dir = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                File.AppendAllText(
                    Path.Combine(dir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n\n");
            }
            catch
            {
                // 忽略日志写入失败
            }
        };
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

        // 初始化后端服务（含旧数据迁移）
        Services = new AppServices();
        Services.Store.Changed += () =>
            DispatcherQueue?.TryEnqueue(() => StoreChanged?.Invoke());

        // 启动时只显示 Dock；启动台不自动弹出，改为手动唤起（Dock 启动台按钮 / 热键 / 托盘菜单）
        Window = new MainWindow();
        // 关闭启动台窗口改为隐藏（不能销毁：销毁后 Dock 的"打开启动台"会操作失效窗口导致卡死）
        GetAppWindow(Window)!.Closing += OnMainWindowClosing;
        // 主题切换：给各窗口根元素设 ElementTheme（运行期改 Application.RequestedTheme 会挂起）
        Services.Theme.ThemeApplied += ApplyThemeToWindows;
        GetAppWindow(Window)?.Hide();

        // Dock 常驻
        Dock = new DockWindow();
        Dock.OpenLibraryRequested += ShowLibrary;
        Dock.ShowDock();

        // 全局热键 Alt+Shift+M
        _hotkeyService = new HotkeyService();
        _hotkeyService.HotkeyPressed += ToggleLibrary;
        _hotkeyService.RegistrationFailed += msg =>
            System.Diagnostics.Debug.WriteLine($"[Hotkey] {msg}");
        _hotkeyService.Start();

        // 首次异步扫描应用目录（缓存为空时）；并监听开始菜单变化
        _ = ScanAndNotifyAsync();
        Services.Watcher.Changed += () => _ = ScanAndNotifyAsync();
        Services.StartWatching();
    }

    private static async Task ScanAndNotifyAsync()
    {
        try
        {
            await Services.ScanAsync();
            DispatcherQueue?.TryEnqueue(() => CatalogChanged?.Invoke());
        }
        catch
        {
            // 扫描失败不影响应用运行
        }
    }

    /// <summary>启动台关闭按钮：取消关闭改为隐藏，窗口保持存活供 Dock 再次打开。</summary>
    private static void OnMainWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting)
        {
            return;
        }
        args.Cancel = true;
        SaveLauncherPositionNow();
        sender.Hide();
    }

    private static void ApplyThemeToWindows(ElementTheme theme)
    {
        if (Window?.Content is FrameworkElement mainRoot)
        {
            mainRoot.RequestedTheme = theme;
        }
        Dock?.ApplyTheme(theme);
    }

    /// <summary>显示启动台。首次显示时恢复上次保存的位置。</summary>
    public static void ShowLibrary()
    {
        var appWindow = GetAppWindow(Window);
        if (appWindow is null)
        {
            return;
        }

        if (!_launcherRestored)
        {
            _launcherRestored = true;
            RestoreLauncherPosition(appWindow);
            appWindow.Changed += OnLauncherWindowChanged;
        }

        appWindow.Show();
        Window.Activate();
    }

    #region 启动台位置持久化

    private static void RestoreLauncherPosition(AppWindow appWindow)
    {
        var ui = Services?.Store.LoadStore().Ui;
        if (ui is null || ui.LauncherX < 0 || ui.LauncherY < 0)
        {
            return;
        }
        MoveLauncherClamped(appWindow, ui.LauncherX, ui.LauncherY);
    }

    private static void MoveLauncherClamped(AppWindow appWindow, int x, int y)
    {
        var size = appWindow.Size;
        var area = DisplayArea.GetFromPoint(
            new PointInt32(x + size.Width / 2, y + size.Height / 2),
            DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        var nx = Math.Clamp(x, work.X, Math.Max(work.X, work.X + work.Width - size.Width));
        var ny = Math.Clamp(y, work.Y, Math.Max(work.Y, work.Y + work.Height - size.Height));
        appWindow.Move(new PointInt32(nx, ny));
    }

    private static void OnLauncherWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidPositionChange)
        {
            return;
        }
        // 最大化/最小化状态下的位置不是用户想要恢复的窗口位置，跳过
        if (sender.Presenter is OverlappedPresenter p && p.State != OverlappedPresenterState.Restored)
        {
            return;
        }
        ScheduleLauncherPositionSave();
    }

    /// <summary>拖动窗口时位置变化频繁，延迟 400ms 落盘避免每帧写文件。</summary>
    private static void ScheduleLauncherPositionSave()
    {
        var dq = DispatcherQueue;
        if (dq is null)
        {
            return;
        }
        var timer = _launcherSaveTimer ??= dq.CreateTimer();
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(400);
        timer.IsRepeating = false;
        timer.Tick -= OnLauncherSaveTimerTick;
        timer.Tick += OnLauncherSaveTimerTick;
        timer.Start();
    }

    private static void OnLauncherSaveTimerTick(DispatcherQueueTimer sender, object args) =>
        SaveLauncherPositionNow();

    private static void SaveLauncherPositionNow()
    {
        if (!_launcherRestored || Services is null || Window is null)
        {
            return;
        }

        var appWindow = GetAppWindow(Window);
        if (appWindow is null)
        {
            return;
        }
        if (appWindow.Presenter is OverlappedPresenter p && p.State != OverlappedPresenterState.Restored)
        {
            return;
        }

        var pos = appWindow.Position;
        var store = Services.Store.LoadStore();
        if (store.Ui.LauncherX == pos.X && store.Ui.LauncherY == pos.Y)
        {
            return;
        }

        store.Ui.LauncherX = pos.X;
        store.Ui.LauncherY = pos.Y;
        Services.Store.SaveStore(store);
    }

    #endregion

    /// <summary>隐藏启动台（不退出进程）。</summary>
    public static void HideLibrary() => GetAppWindow(Window)?.Hide();

    /// <summary>热键切换启动台显隐。</summary>
    private static void ToggleLibrary()
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            var appWindow = GetAppWindow(Window);
            if (appWindow is not null && appWindow.IsVisible)
            {
                HideLibrary();
            }
            else
            {
                ShowLibrary();
            }
        });
    }

    private static AppWindow? GetAppWindow(Window window)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        return AppWindow.GetFromWindowId(id);
    }

    /// <summary>退出应用。</summary>
    public static void ExitApp()
    {
        _exiting = true; // 允许真正关闭窗口，不再拦截为隐藏
        SaveLauncherPositionNow();
        _instance?._hotkeyService?.Dispose();
        Application.Current.Exit();
    }
}
