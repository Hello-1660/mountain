using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Mountain.Models;
using Mountain.Services;
using Windows.Graphics;

namespace Mountain;

/// <summary>
/// 应用入口：常驻 Dock 进程 + 按需启动的独立启动台子进程 + 托盘 + 全局热键。
/// 启动台关闭时整个子进程退出，下次打开由新进程重建；登录自启时只显示 Dock。
/// </summary>
public partial class App : Application
{
    private static App? _instance;

    /// <summary>启动台子进程内的窗口；常驻 Dock 进程里始终为 null。</summary>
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
    private static bool _isLauncherProcess;
    private static int _ownerPid;
    private static int _requestedExitCode;
    private static LauncherBridge? _launcherBridge;
    private static DataChangeWatcher? _dataWatcher;

    // 启动台窗口几何（大小 + 位置）持久化；搜索词/分组等数据状态不保存。
    private static DispatcherQueueTimer? _launcherSaveTimer;
    private static ElementTheme _appliedTheme = ElementTheme.Default;

    // 恢复保存的窗口大小时的下限（物理像素），避免异常值把窗口压成不可用大小。
    private const int MinLauncherWidth = 640;
    private const int MinLauncherHeight = 480;

    /// <summary>启动台子进程对应的常驻 Dock 进程 PID；常驻进程内为 null。</summary>
    public static int? OwnerProcessId => _ownerPid > 0 ? _ownerPid : null;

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
        var startup = LauncherBridge.ParseStartupOptions(Environment.GetCommandLineArgs());
        _isLauncherProcess = startup.IsLauncherProcess;
        _ownerPid = startup.OwnerPid ?? 0;

        // 初始化后端服务（含旧数据迁移）
        Services = new AppServices();
        Services.Store.Changed += OnLocalStoreChanged;
        // 主题切换：给各窗口根元素设 ElementTheme（运行期改 Application.RequestedTheme 会挂起）。
        // 先订阅再建窗，启动末尾再套用持久化主题，保证 Main/Dock 都拿到正确主题。
        Services.Theme.ThemeApplied += ApplyThemeToWindows;

        if (_isLauncherProcess)
        {
            StartLauncherProcess(startup);
            return;
        }

        StartDockProcess();
    }

    private static void OnLocalStoreChanged()
    {
        DispatcherQueue?.TryEnqueue(() => StoreChanged?.Invoke());
    }

    /// <summary>
    /// 常驻进程：只创建 Dock、托盘、全局热键、目录监听和后台扫描，不创建启动台窗口。
    /// 启动台窗口在独立的短命子进程中创建，关闭后整个子进程退出，原生内存全部交还系统。
    /// </summary>
    private static void StartDockProcess()
    {
        _launcherBridge = new LauncherBridge();
        _launcherBridge.ProcessExited += OnLauncherProcessExited;
        _dataWatcher = new DataChangeWatcher(
            Services.Store.StorePath, Services.Store.CatalogPath,
            OnExternalStoreFileChanged, OnExternalCatalogFileChanged);
        _dataWatcher.Start();

        // 常驻进程只显示 Dock，从不创建 MainWindow；启动台由短命子进程承载。
        Dock = new DockWindow();
        Dock.OpenLibraryRequested += ShowLibrary;
        Dock.ShowDock();

        // 套用上次保存的主题（System/Light/Dark）。
        Services.Theme.Apply(ParseStoredTheme(Services.Store.LoadStore().Ui.Theme));

        // 全局热键 Alt+Shift+M
        _instance!._hotkeyService = new HotkeyService();
        _instance._hotkeyService.HotkeyPressed += ToggleLibrary;
        _instance._hotkeyService.RegistrationFailed += msg =>
            System.Diagnostics.Debug.WriteLine($"[Hotkey] {msg}");
        _instance._hotkeyService.Start();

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

    /// <summary>
    /// 启动台子进程：没有 Dock/托盘/热键/后台扫描，只创建启动台窗口并等待常驻进程的短命令。
    /// 窗口关闭即退出整个进程，这是 WinUI 原生资源真正归还系统的边界。
    /// </summary>
    private static void StartLauncherProcess(LauncherStartupOptions startup)
    {
        _launcherBridge = new LauncherBridge();
        _dataWatcher = new DataChangeWatcher(
            Services.Store.StorePath, Services.Store.CatalogPath,
            OnExternalStoreFileChanged, OnExternalCatalogFileChanged);

        // 新建窗口不会收到之前的 ThemeApplied 广播，先补上当前持久化主题。
        Services.Theme.Apply(ParseStoredTheme(Services.Store.LoadStore().Ui.Theme));

        ShowLibraryLocal();
        _dataWatcher.Start();
        _launcherBridge.StartServer(command =>
            DispatcherQueue?.TryEnqueue(() => HandleLauncherCommand(command)));

        if (startup.InitialCommand != "show")
        {
            HandleLauncherCommand(startup.InitialCommand);
        }

        if (startup.OwnerPid is > 0)
        {
            WatchOwnerProcess(startup.OwnerPid.Value);
        }
    }

    private static void WatchOwnerProcess(int pid)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using var owner = Process.GetProcessById(pid);
                await owner.WaitForExitAsync().ConfigureAwait(false);
            }
            catch
            {
                // 常驻进程已退出或无法打开：下面关闭启动台
            }

            if (_exiting)
            {
                return;
            }

            DispatcherQueue?.TryEnqueue(() =>
            {
                if (!_exiting)
                {
                    ExitApp();
                }
            });
        });
    }

    private static void OnExternalStoreFileChanged()
    {
        if (_exiting)
        {
            return;
        }

        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_exiting)
            {
                return;
            }

            try
            {
                var theme = ParseStoredTheme(Services.Store.LoadStore().Ui.Theme);
                if (Services.Theme.Current != theme)
                {
                    Services.Theme.Apply(theme);
                }
            }
            catch
            {
                // 极端情况下文件正在替换，忽略；下一次修改/启动会重读
            }

            try { StoreChanged?.Invoke(); } catch { /* 单个订阅方异常不影响其它 */ }
        });
    }

    private static void OnExternalCatalogFileChanged()
    {
        if (_exiting)
        {
            return;
        }

        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_exiting)
            {
                return;
            }

            try { CatalogChanged?.Invoke(); } catch { /* 单个订阅方异常不影响其它 */ }
        });
    }

    private static void OnLauncherProcessExited(int exitCode)
    {
        if (_isLauncherProcess || _exiting)
        {
            return;
        }

        if (exitCode == LauncherBridge.UpdateExitCode)
        {
            // 用户确认更新：启动台子进程退出后，常驻 Dock 也必须退出，安装程序才能替换全部文件。
            DispatcherQueue?.TryEnqueue(ExitApp);
        }
    }

    private static void HandleLauncherCommand(string command)
    {
        if (!_isLauncherProcess || _exiting)
        {
            return;
        }

        if (string.Equals(command, "show", StringComparison.OrdinalIgnoreCase))
        {
            ShowLibraryLocal();
        }
        else if (string.Equals(command, "toggle", StringComparison.OrdinalIgnoreCase))
        {
            if (_ownerPid > 0 && Window is not null && GetAppWindow(Window)?.IsVisible == true)
            {
                Window.Close();
            }
            else
            {
                ShowLibraryLocal();
            }
        }
        else if (string.Equals(command, "close", StringComparison.OrdinalIgnoreCase))
        {
            if (Window is not null)
            {
                Window.Close();
            }
            else
            {
                ExitApp();
            }
        }
        else if (string.Equals(command, "update", StringComparison.OrdinalIgnoreCase))
        {
            ShowLibraryLocal();
            _ = CheckForUpdatesAsync(manual: true);
        }
        else if (command.StartsWith("settings", StringComparison.OrdinalIgnoreCase))
        {
            string? category = null;
            var colon = command.IndexOf(':');
            if (colon >= 0 && colon + 1 < command.Length)
            {
                category = command[(colon + 1)..];
            }
            ShowSettingsLocal(category);
        }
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

    private static async Task CheckForUpdatesAsync(bool manual = false)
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
            var result = await Services.Updates.CheckAsync(manual);
            if (_exiting || result.Status != UpdateCheckStatus.UpdateAvailable || result.Info is not { } info)
            {
                return;
            }

            if (!_isLauncherProcess)
            {
                // 更新提示必须显示在启动台自己的 XamlRoot 上：让短命启动台进程以 update 命令启动并弹窗。
                _launcherBridge?.StartOrSend("update");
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
            ShowLibraryLocal();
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
                Window.Close();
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
    /// 关闭启动台时保存窗口几何与待落盘设置。独立启动台进程允许窗口真正关闭并随即退出整个进程；
    /// WinUI 3 在进程内销毁含 Page/模板的窗口会残留原生视觉树（microsoft-ui-xaml#12833），
    /// 隐藏复用也会把整棵视觉树留在常驻进程里。退出短命进程由系统统一回收这些原生资源。
    /// </summary>
    private static void OnLauncherWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        _launcherSaveTimer?.Stop();
        SaveLauncherGeometry(sender);
        // 关闭前把设置页里尚未落盘的滑杆/Dock 预览等编辑写入 store。
        (Window as MainWindow)?.NotifyHidden();

        if (!_exiting && !_isLauncherProcess)
        {
            args.Cancel = true;
            sender.Hide();
        }
    }

    /// <summary>窗口销毁后清掉引用；启动台子进程随即退出，让系统收回全部原生内存。</summary>
    private static void OnLauncherWindowClosed(object sender, WindowEventArgs args)
    {
        _launcherSaveTimer?.Stop();
        if (sender is MainWindow window)
        {
            window.DetachFromAppEvents();
        }
        Window = null;

        if (_isLauncherProcess)
        {
            _exiting = true;
            _dataWatcher?.Dispose();
            _launcherBridge?.Dispose();
            Application.Current.Exit();
        }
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

    /// <summary>显示启动台：常驻进程唤起短命启动台子进程（或给已运行的子进程发 show）。</summary>
    public static void ShowLibrary()
    {
        if (_exiting)
        {
            return;
        }

        if (!_isLauncherProcess)
        {
            _launcherBridge?.StartOrSend("show");
            return;
        }

        ShowLibraryLocal();
    }

    private static void ShowLibraryLocal()
    {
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

    /// <summary>关闭启动台：常驻进程通知子进程退出；子进程内直接关闭窗口。</summary>
    public static void CloseLibrary()
    {
        if (_isLauncherProcess)
        {
            Window?.Close();
        }
        else
        {
            _launcherBridge?.StartOrSend("close");
        }
    }

    /// <summary>启动台当前是否在运行（常驻进程中以短命子进程是否存在为准）。</summary>
    public static bool IsLibraryVisible
    {
        get
        {
            if (_isLauncherProcess)
            {
                return Window is not null && GetAppWindow(Window)?.IsVisible == true;
            }

            return _launcherBridge?.IsRunning == true;
        }
    }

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

        if (!_isLauncherProcess)
        {
            var command = string.IsNullOrWhiteSpace(category)
                ? "settings"
                : "settings:" + category.Trim();
            _launcherBridge?.StartOrSend(command);
            return;
        }

        ShowSettingsLocal(category);
    }

    private static void ShowSettingsLocal(string? category)
    {
        ShowLibraryLocal();
        (Window as MainWindow)?.ShowSettings(category);
    }

    /// <summary>热键切换启动台显隐（可见时真关闭）。</summary>
    private static void ToggleLibrary()
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (!_isLauncherProcess)
            {
                if (_launcherBridge?.IsRunning == true)
                {
                    _launcherBridge.StartOrSend("toggle");
                }
                else
                {
                    _launcherBridge?.StartOrSend("show");
                }
                return;
            }

            if (Window is not null && GetAppWindow(Window) is { IsVisible: true })
            {
                Window.Close();
            }
            else
            {
                ShowLibraryLocal();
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
        _dataWatcher?.Dispose();
        _dataWatcher = null;

        if (_isLauncherProcess)
        {
            _launcherBridge?.Dispose();
        }
        else
        {
            // 连同启动台子进程一起收掉，避免安装/退出后留下孤儿窗口进程。
            _launcherBridge?.SendOrClose();
        }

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
        if (_requestedExitCode != 0)
        {
            Environment.Exit(_requestedExitCode);
        }
        else
        {
            Application.Current.Exit();
        }
    }

    /// <summary>
    /// 用户确认更新后退出：启动台子进程用特殊退出码通知常驻 Dock 一起退出，
    /// 安装脚本同时等待两个 PID，避免仍被占用的文件导致静默安装失败。
    /// </summary>
    public static void ExitForUpdate()
    {
        _requestedExitCode = LauncherBridge.UpdateExitCode;
        ExitApp();
    }
}
