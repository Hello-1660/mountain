using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Mountain;

/// <summary>
/// The application window. This hosts a Frame that displays pages. Add your
/// UI and logic to MainPage.xaml / MainPage.xaml.cs instead of here so you
/// can use Page features such as navigation events and the Loaded lifecycle.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly MainPage? _page;
    private FrameworkElement? _root;

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon("Assets/AppIcon.ico");

        // TitleBar 控件跟随 XAML 主题（RequestedTheme），但最小化/最大化/关闭这组系统绘制按钮
        // 的主题是单独的：浅色模式下不设置 PreferredTheme 会继续画白色字形 → 白底白字看不清。
        // 按根元素解析后的 ActualTheme 同步标题栏按钮主题，并在跟随系统/切换主题时保持同步。
        if (Content is FrameworkElement root)
        {
            _root = root;
            root.ActualThemeChanged += OnRootActualThemeChanged;
            SyncCaptionButtonTheme(root.ActualTheme);
        }

        // Navigate the root frame to the main page on startup.
        RootFrame.Navigate(typeof(MainPage));
        _page = RootFrame.Content as MainPage;
    }

    /// <summary>
    /// 窗口关闭后的清理入口，由 App 的静态 Closed 处理器调用。
    /// 不在 Window 自己的 Closed 事件上挂捕获 this 的 lambda：Window 不是 DependencyObject，
    /// 原生对象 → 闭包 → Window 的环无法被 XAML Reference Tracker 打破。
    /// </summary>
    public void DetachFromAppEvents()
    {
        if (_root is not null)
        {
            _root.ActualThemeChanged -= OnRootActualThemeChanged;
            _root = null;
        }
        _page?.DetachFromAppEvents();
    }

    /// <summary>在主窗口右侧内容区直接打开设置页（由托盘/Dock 入口调用）。</summary>
    public void ShowSettings(string? category = null) => _page?.OpenSettings(category);

    /// <summary>窗口即将被隐藏（关闭按钮/热键）：把设置页里未落盘的编辑先保存。</summary>
    public void NotifyHidden() => _page?.OnWindowHidden();

    private void OnRootActualThemeChanged(FrameworkElement sender, object args)
    {
        SyncCaptionButtonTheme(sender.ActualTheme);
    }

    /// <summary>
    /// 让系统绘制的标题栏按钮（最小化/最大化/关闭）与应用实际显示的明暗一致。
    /// 必须在根元素 RequestedTheme 生效后按 ActualTheme 取（Default=跟随系统 时不能按请求值猜）。
    /// </summary>
    private void SyncCaptionButtonTheme(ElementTheme actualTheme)
    {
        try
        {
            AppWindow.TitleBar.PreferredTheme = actualTheme == ElementTheme.Dark
                ? TitleBarTheme.Dark
                : TitleBarTheme.Light;
        }
        catch
        {
            // 极旧系统/不支持 PreferredTheme 时忽略，标题内容不受影响。
        }
    }
}
