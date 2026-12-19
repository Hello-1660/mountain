using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Mountain.Models;
using Mountain.Services;
using Windows.Graphics;

namespace Mountain;

/// <summary>
/// 应用入口：常驻 Dock + 按需创建的启动台 + 托盘 + 全局热键。
/// 启动台关闭即销毁，下次打开时重建并只恢复窗口大小/位置；登录自启时只显示 Dock。
/// </summary>
public partial class App : Application
{
    private static App? _instance;

    /// <summary>启动台窗口（按需创建；关闭即销毁，未打开时为 null）。</summary>
    public static Window? Window { get; private set; }

    /// <summary>Dock 窗口（常驻）。</summary>
    public static DockWindow Dock { get; private set; } = null!;

    public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

    /// <summary>全局服务容器（存储/扫描/启动/图标/监听/主题）。</summary>
    public static AppServices Services { get; private set; } = null!;

    /// <summary>应用目录扫描完成后触发，ViewModel 据此刷新数据。</summary>
    public static event Action? CatalogChanged;

    /// <summary>存储数据变化后触发（UI 线程），Dock/启动台据此刷新。</summary>
    public static event Action? StoreChanged;

    /// <summary>应用开始启动（UI 线程）：界面据此显示“正在启动…”提示。</summary>
    public static event Action<AppEntry>? LaunchStarting;

    /// <summary>应用启动调用结束（UI 线程）：界面据此显示成功/失败提示。</summary>
    public static event Action<AppEntry, bool>? LaunchCompleted;

    /// <summary>开机自启状态可能已变化（设置页切换后触发，托盘菜单据此刷新勾选状态）。</summary>
    public static event Action? StartupStateChanged;

    public static nint WindowHandle =>
        Window is null ? nint.Zero : WinRT.Interop.WindowNative.GetWindowHandle(Window);

    private HotkeyService? _hotkeyService;
    private static volatile bool _exiting;
    private static Timer? _watchdogTimer;
    private static int _watchdogBusy;
    private static int _catalogNotifyQueued;
    private static int _updateCheckRunning;

    // 启动台窗口几何（大小 + 位置）持久化；搜索词/分组等数据状态不保存。
    private static DispatcherQueueTimer? _launcherSaveTimer;
    private static ElementTheme _appliedTheme = ElementTheme.Default;

    // 恢复保存的窗口大小时的下限（物理像素），避免异常值把窗口压成不可用大小。
    private const int MinLauncherWidth = 640;
    private const int MinLauncherHeight = 480;

    public App()
    {
        _instance = this;
        InitializeComponent();

        // 开发期：把未处理异常写到 crash.log，便于定位崩溃
        UnhandledException += (_, e) =>
        {
            try
            {
                var dir = AppEnvironment.LocalDataDirectory;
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
        // 主题切换：给各窗口根元素设 ElementTheme（运行期改 Application.RequestedTheme 会挂起）。
        // 先订阅再建窗，启动末尾再套用持久化主题，保证 Main/Dock 都拿到正确主题。
        Services.Theme.ThemeApplied += ApplyThemeToWindows;

        // 启动时只显示 Dock；启动台不预创建，首次唤起时按需 new MainWindow（关闭即销毁，下次重建）。
        // Dock 常驻
        Dock = new DockWindow();
        Dock.OpenLibraryRequested += ShowLibrary;
        Dock.ShowDock();

        // 套用上次保存的主题（System/Light/Dark）。
        Services.Theme.Apply(ParseStoredTheme(Services.Store.LoadStore().Ui.Theme));

        // 全局热键 Alt+Shift+M
        _hotkeyService = new HotkeyService();
        _hotkeyService.HotkeyPressed += ToggleLibrary;
        _hotkeyService.RegistrationFailed += msg =>
            System.Diagnostics.Debug.WriteLine($"[Hotkey] {msg}");
        _hotkeyService.Start();

        // 首次异步扫描应用目录（缓存为空时）；并监听开始菜单变化
        _ = ScanAndNotifyAsync();
        Services.Watcher.Changed += OnWatcherChanged;
        Services.StartWatching();

        // 周期看门狗（~20s，线程池回调）：后台校验目录缓存是否过期（目标 exe 被移动/删除、
        // exe/ico 原地更新、商店应用安装/卸载、watcher 漏事件等），过期才触发合并重扫。
        // 最长 MaxCacheAge（5 分钟）兜底；lnk 增删改仍由 watcher 走到 ~800ms 内的重扫。
        _watchdogTimer?.Dispose();
        _watchdogTimer = new Timer(
            OnWatchdogTick,
            null,
            CatalogCachePolicy.PollInterval,
            CatalogCachePolicy.PollInterval);

        // 版本检查：启动 8 秒后最多检查一次（UpdateService 内部再用 lastCheckUnix 限制为每 24 小时一次）。
        ScheduleStartupUpdateCheck();
    }

    /// <summary>启动后的延迟版本检查（不阻塞 UI；失败/无网络静默忽略）。</summary>
    private static void ScheduleStartupUpdateCheck()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(8);
        timer.IsRepeating = false;
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            await CheckForUpdatesAsync();
        };
        timer.Start();
    }

    private static async Task CheckForUpdatesAsync()
    {
        if (_exiting || Services is null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _updateCheckRunning, 1) == 1)
        {
            return;
        }

        try
        {
            var result = await Services.Updates.CheckAsync(manual: false);
            if (_exiting || result.Status != UpdateCheckStatus.UpdateAvailable || result.Info is not { } info)
            {
                return;
            }

            await ShowUpdateDialogAsync(info);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Update] check failed: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _updateCheckRunning, 0);
        }
    }

    /// <summary>
    /// 在启动台的 XamlRoot 上弹出更新提示。若启动台没开，会临时打开；对话关闭（且未开始更新）后再关掉。
    /// </summary>
    private static async Task ShowUpdateDialogAsync(UpdateInfo info)
    {
        if (_exiting || Services is null)
        {
            return;
        }

        var openedLauncher = Window is null || GetAppWindow(Window)?.IsVisible != true;
        if (openedLauncher)
        {
            ShowLibrary();
        }

        XamlRoot? root = null;
        for (var i = 0; i < 40; i++)
        {
            root = (Window?.Content as FrameworkElement)?.XamlRoot;
            if (root is not null)
            {
                break;
            }
            await Task.Delay(50);
        }

        if (root is null)
        {
            return;
        }

        try
        {
            await UpdateDialog.ShowAsync(root, info, Services.Updates);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Update] dialog failed: {ex.Message}");
        }
        finally
        {
            if (openedLauncher && !_exiting && Window is not null)
            {
                CloseLibrary();
            }
        }
    }

    private static void OnWatcherChanged()
    {
        if (_exiting)
        {
            return;
        }

        _ = ScanAndNotifyAsync();
    }

    /// <summary>
    /// 目录扫描统一入口（启动 / watcher / 看门狗 / 手动刷新共用）。AppServices.ScanAsync 负责
    /// 合并请求（同一时刻最多一个扫描在跑；扫描期间到达的请求追加一次后续扫描）。
    /// 扫描成功后清理不再引用的旧图标缓存，再通知 UI 重读目录；任何异常都不允许掀翻调用线程。
    /// </summary>
    private static async Task ScanAndNotifyAsync()
    {
        await RefreshCatalogAsync();
    }

    /// <summary>
    /// 手动/显式刷新应用目录：合并扫描、清理旧图标缓存并通知 UI；设置页的“立即刷新”使用。
    /// 返回是否成功完成一次刷新。
    /// </summary>
    public static async Task<bool> RefreshCatalogAsync()
    {
        try
        {
            if (_exiting || Services is null)
            {
                return false;
            }

            var catalog = await Services.ScanAsync();
            if (catalog is null || _exiting)
            {
                return false;
            }

            Services.PruneIconCache(catalog);
            NotifyCatalogChanged();
            return true;
        }
        catch
        {
            // 扫描失败不影响应用运行；下一轮 watcher/看门狗会再试
            return false;
        }
    }

    /// <summary>看门狗回调（线程池线程）：只读校验缓存；过期才触发一次合并扫描，异常绝不外抛。</summary>
    private static void OnWatchdogTick(object? state)
    {
        if (_exiting)
        {
            return;
        }

        // 上一轮校验/触发尚未结束时跳过本次，避免回调堆积。
        if (Interlocked.Exchange(ref _watchdogBusy, 1) == 1)
        {
            return;
        }

        try
        {
            if (_exiting)
            {
                return;
            }

            if (Services.Catalog.IsStale(CatalogCachePolicy.MaxCacheAge) && !_exiting)
            {
                _ = ScanAndNotifyAsync();
            }
        }
        catch
        {
            // 看门狗异常不能逃逸到线程池；下个周期再试。
        }
        finally
        {
            Volatile.Write(ref _watchdogBusy, 0);
        }
    }

    /// <summary>
    /// 通知所有界面目录已变化（在 UI 线程触发 <see cref="CatalogChanged"/>）。
    /// 连续多次调用会合并为一次（入队后到回调执行前不重复入队）；目录重读以最新持久化状态为准。
    /// 供扫描完成，以及 UI 层（如“已移除的应用”重新添加成功）主动刷新其它界面使用。
    /// </summary>
    public static void NotifyCatalogChanged()
    {
        var dispatcher = DispatcherQueue;
        if (dispatcher is null)
        {
            try
            {
                CatalogChanged?.Invoke();
            }
            catch
            {
                // 单个订阅方异常不影响其它
            }
            return;
        }

        if (Interlocked.Exchange(ref _catalogNotifyQueued, 1) == 1)
        {
            return;
        }

        try
        {
            var enqueued = dispatcher.TryEnqueue(() =>
            {
                Interlocked.Exchange(ref _catalogNotifyQueued, 0);
                try
                {
                    CatalogChanged?.Invoke();
                }
                catch
                {
                    // 单个订阅方异常不影响其它刷新
                }
            });

            if (!enqueued)
            {
                Interlocked.Exchange(ref _catalogNotifyQueued, 0);
            }
        }
        catch
        {
            Interlocked.Exchange(ref _catalogNotifyQueued, 0);
        }
    }

    /// <summary>
    /// 关闭启动台时保存窗口大小与位置，然后隐藏并复用同一个窗口。
    ///
    /// 不能在这里真销毁窗口再重建：Windows App SDK 2.7.2 的 WinUI 3 在关闭包含 Page /
    /// 列表模板内容的窗口时，会把 XamlRoot、岛和整棵视觉树留在进程里（microsoft-ui-xaml#12833，
    /// 另有标题栏资源 microsoft/WindowsAppSDK#7001），每次重建约多占 15–20 MB 且不回收。
    /// 复用窗口可避开这个框架缺陷；窗口只在 App 退出时（_exiting）真正关闭。
    /// </summary>
    private static void OnLauncherWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        _launcherSaveTimer?.Stop();
        SaveLauncherGeometry(sender);
        // 隐藏复用窗口前，把设置页里尚未落盘的滑杆/Dock 预览等编辑写入 store（原 ContentDialog 的 finally 语义）。
        (Window as MainWindow)?.NotifyHidden();

        if (!_exiting)
        {
            args.Cancel = true;
            sender.Hide();
        }
    }

    /// <summary>窗口销毁后清掉引用（仅 App 退出时走到这里）。</summary>
    private static void OnLauncherWindowClosed(object sender, WindowEventArgs args)
    {
        _launcherSaveTimer?.Stop();
        if (sender is MainWindow window)
        {
            window.DetachFromAppEvents();
        }
        Window = null;
    }

    private static void ApplyThemeToWindows(ElementTheme theme)
    {
        _appliedTheme = theme;
        if (Window?.Content is FrameworkElement mainRoot)
        {
            mainRoot.RequestedTheme = theme;
        }
        Dock?.ApplyTheme(theme);
    }

    private static AppTheme ParseStoredTheme(string? value) =>
        Enum.TryParse<AppTheme>(value, ignoreCase: true, out var theme) ? theme : AppTheme.System;

    /// <summary>
    /// 切换并持久化主题（外观设置使用）。System / Light / Dark 通过 ThemeService 广播到 Main/Dock。
    /// </summary>
    public static void ApplyTheme(AppTheme theme)
    {
        if (Services is null || _exiting)
        {
            return;
        }

        Services.Theme.Apply(theme);
        var store = Services.Store.LoadStore();
        var value = theme.ToString();
        if (!string.Equals(store.Ui.Theme, value, StringComparison.OrdinalIgnoreCase))
        {
            store.Ui.Theme = value;
            Services.Store.SaveStore(store);
        }
    }

    /// <summary>
    /// 显示启动台。未打开（从未创建或已真关闭）时新建 MainWindow，并恢复上次保存的大小与位置。
    /// 搜索词、选中分组、滚动位置等数据状态不保存、不恢复。
    /// </summary>
    public static void ShowLibrary()
    {
        if (_exiting)
        {
            return;
        }

        if (Window is null)
        {
            CreateLauncherWindow();
        }

        if (Window is null)
        {
            return;
        }

        var appWindow = GetAppWindow(Window);
        if (appWindow is null)
        {
            return;
        }

        appWindow.Show();
        Window.Activate();
    }

    /// <summary>新建启动台窗口，接上几何持久化、主题与关闭清理。</summary>
    private static void CreateLauncherWindow()
    {
        var window = new MainWindow();
        Window = window;

        var appWindow = GetAppWindow(window);
        if (appWindow is not null)
        {
            RestoreLauncherGeometry(appWindow);
            appWindow.Changed += OnLauncherWindowChanged;
            appWindow.Closing += OnLauncherWindowClosing;
        }

        // 新建窗口不会收到之前的 ThemeApplied 广播，按最近一次主题补设
        // （MainWindow 内部订阅 ActualThemeChanged 会同步标题栏按钮主题）。
        if (window.Content is FrameworkElement root)
        {
            root.RequestedTheme = _appliedTheme;
        }

        window.Closed += OnLauncherWindowClosed;
    }

    #region 启动台窗口几何持久化（只保存大小 + 位置）

    /// <summary>
    /// 恢复上次保存的窗口大小与位置（物理像素），并夹紧到目标显示器工作区。
    /// 旧 store 没有 launcherWidth/Height 时保持系统默认大小；只恢复几何，不恢复数据状态。
    /// </summary>
    private static void RestoreLauncherGeometry(AppWindow appWindow)
    {
        var ui = Services?.Store.LoadStore().Ui;
        if (ui is null)
        {
            return;
        }

        var hasSize = ui.LauncherWidth > 0 && ui.LauncherHeight > 0;
        var hasPosition = ui.LauncherX >= 0 && ui.LauncherY >= 0;
        var size = appWindow.Size;
        var pos = appWindow.Position;

        var targetW = hasSize ? ui.LauncherWidth : size.Width;
        var targetH = hasSize ? ui.LauncherHeight : size.Height;
        var targetX = hasPosition ? ui.LauncherX : pos.X;
        var targetY = hasPosition ? ui.LauncherY : pos.Y;

        var area = DisplayArea.GetFromPoint(
            new PointInt32(targetX + targetW / 2, targetY + targetH / 2),
            DisplayAreaFallback.Primary);
        var work = area.WorkArea;

        if (hasSize)
        {
            targetW = Math.Clamp(targetW, MinLauncherWidth, Math.Max(MinLauncherWidth, work.Width));
            targetH = Math.Clamp(targetH, MinLauncherHeight, Math.Max(MinLauncherHeight, work.Height));
            if (targetW != size.Width || targetH != size.Height)
            {
                appWindow.Resize(new SizeInt32(targetW, targetH));
            }
        }

        if (hasPosition)
        {
            MoveLauncherClamped(appWindow, targetX, targetY);
        }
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
        if (!args.DidPositionChange && !args.DidSizeChange)
        {
            return;
        }
        // 最大化/最小化状态下的位置和大小不是用户想恢复的窗口几何，跳过
        if (sender.Presenter is OverlappedPresenter p && p.State != OverlappedPresenterState.Restored)
        {
            return;
        }
        ScheduleLauncherGeometrySave();
    }

    /// <summary>拖动/缩放窗口时几何变化频繁，延迟 400ms 落盘避免每帧写文件。</summary>
    private static void ScheduleLauncherGeometrySave()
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
        timer.Tick -= OnLauncherGeometrySaveTimerTick;
        timer.Tick += OnLauncherGeometrySaveTimerTick;
        timer.Start();
    }

    private static void OnLauncherGeometrySaveTimerTick(DispatcherQueueTimer sender, object args) =>
        SaveLauncherGeometryNow();

    private static void SaveLauncherGeometryNow()
    {
        if (Services is null || Window is null)
        {
            return;
        }

        var appWindow = GetAppWindow(Window);
        if (appWindow is not null)
        {
            SaveLauncherGeometry(appWindow);
        }
    }

    private static void SaveLauncherGeometry(AppWindow appWindow)
    {
        if (Services is null)
        {
            return;
        }
        if (appWindow.Presenter is OverlappedPresenter p && p.State != OverlappedPresenterState.Restored)
        {
            return;
        }

        var pos = appWindow.Position;
        var size = appWindow.Size;
        var store = Services.Store.LoadStore();
        var ui = store.Ui;
        if (ui.LauncherX == pos.X && ui.LauncherY == pos.Y &&
            ui.LauncherWidth == size.Width && ui.LauncherHeight == size.Height)
        {
            return;
        }

        ui.LauncherX = pos.X;
        ui.LauncherY = pos.Y;
        ui.LauncherWidth = size.Width;
        ui.LauncherHeight = size.Height;
        Services.Store.SaveStore(store);
    }

    #endregion

    /// <summary>关闭启动台（真关闭窗口；下次 ShowLibrary 重新创建）。</summary>
    public static void CloseLibrary() => Window?.Close();

    /// <summary>启动台窗口当前是否可见。</summary>
    public static bool IsLibraryVisible =>
        Window is not null && GetAppWindow(Window)?.IsVisible == true;

    /// <summary>
    /// 启动一个应用（所有入口共用：启动台单击/双击/右键、Dock 磁贴）。
    /// 启动前触发 <see cref="LaunchStarting"/>，启动调用结束后触发 <see cref="LaunchCompleted"/>，
    /// 界面据此显示“正在启动 / 已启动 / 启动失败”的提示。
    /// </summary>
    public static async Task<bool> LaunchAppAsync(AppEntry entry)
    {
        if (entry is null)
        {
            return false;
        }

        try
        {
            LaunchStarting?.Invoke(entry);
        }
        catch
        {
            // 提示失败不影响启动
        }

        // 让出一次消息循环，保证“正在启动…”先渲染出来（启动调用本身是同步的）。
        await Task.Delay(20);

        var ok = false;
        try
        {
            ok = Services?.Launch.Launch(entry) ?? false;
        }
        catch
        {
            ok = false;
        }

        try
        {
            LaunchCompleted?.Invoke(entry, ok);
        }
        catch
        {
            // 提示失败不影响启动结果
        }

        return ok;
    }

    /// <summary>通知托盘菜单的“开机自动启动”勾选状态需要重新读取。</summary>
    public static void NotifyStartupStateChanged()
    {
        try
        {
            StartupStateChanged?.Invoke();
        }
        catch
        {
            // 忽略订阅方异常
        }
    }

    /// <summary>
    /// 显示启动台并在右侧内容区直接打开设置（不再弹独立的设置对话框）。
    /// <paramref name="category"/> 为 null 时显示设置首页；"dock" 等可直接进入对应分类。
    /// </summary>
    public static void ShowSettings(string? category = null)
    {
        if (_exiting)
        {
            return;
        }

        ShowLibrary();
        (Window as MainWindow)?.ShowSettings(category);
    }

    /// <summary>热键切换启动台显隐（可见时真关闭）。</summary>
    private static void ToggleLibrary()
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (Window is not null && GetAppWindow(Window) is { IsVisible: true })
            {
                CloseLibrary();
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
        _exiting = true;
        SaveLauncherGeometryNow();

        // 停止看门狗与 watcher，退出过程中不再触发扫描/刷新。
        try
        {
            _watchdogTimer?.Dispose();
            _watchdogTimer = null;
        }
        catch
        {
            // 忽略
        }
        try
        {
            Services?.Watcher.Dispose();
        }
        catch
        {
            // 忽略
        }

        _instance?._hotkeyService?.Dispose();
        Application.Current.Exit();
    }
}
