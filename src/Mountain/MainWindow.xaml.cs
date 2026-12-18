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
            root.ActualThemeChanged += (_, _) => SyncCaptionButtonTheme(root.ActualTheme);
            SyncCaptionButtonTheme(root.ActualTheme);
        }

        // Navigate the root frame to the main page on startup.
        RootFrame.Navigate(typeof(MainPage));
        _page = RootFrame.Content as MainPage;

        // 真关闭：让页面 ViewModel 退订 App 的全局事件，否则旧 VM 会被静态事件一直引用、无法回收。
        Closed += (_, _) => _page?.ViewModel.DetachFromAppEvents();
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
