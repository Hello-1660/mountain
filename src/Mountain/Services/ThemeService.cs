using Microsoft.UI.Xaml;

namespace Mountain.Services;

/// <summary>
/// 主题模式：跟随系统 / 亮色 / 暗色。
/// </summary>
public enum AppTheme
{
    System,
    Light,
    Dark
}

/// <summary>
/// 管理应用主题。
/// 注意：运行期不能改 Application.Current.RequestedTheme——WinUI 3 下会挂起/死锁。
/// 正确做法是给各窗口根元素设 FrameworkElement.RequestedTheme（ElementTheme）。
/// </summary>
public sealed class ThemeService
{
    public AppTheme Current { get; private set; } = AppTheme.System;

    /// <summary>主题变化：窗口根元素据此设置 ElementTheme。</summary>
    public event Action<ElementTheme>? ThemeApplied;

    /// <summary>应用主题（通知所有窗口根元素切换 ElementTheme）。</summary>
    public void Apply(AppTheme theme)
    {
        Current = theme;
        var elementTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        ThemeApplied?.Invoke(elementTheme);
    }
}
