using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Mountain.Services;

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

    public App()
    {
        _instance = this;
        InitializeComponent();

        // 开发期：把未处理异常写到 crash.log，便于定位崩溃
        UnhandledException += (_, e) =>
        {
            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Mountain");
                Directory.CreateDirectory(dir);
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

        // 判断是否登录自启：自启只显示 Dock，正常启动显示启动台
        var isBackgroundStart = Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));

        // 启动台窗口：正常启动显示并置前，自启时隐藏
        Window = new MainWindow();
        if (isBackgroundStart)
        {
            GetAppWindow(Window)?.Hide();
        }
        else
        {
            ShowLibrary();
        }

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

    /// <summary>显示启动台。</summary>
    public static void ShowLibrary()
    {
        GetAppWindow(Window)?.Show();
        Window.Activate();
    }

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
        _instance?._hotkeyService?.Dispose();
        Application.Current.Exit();
    }
}
