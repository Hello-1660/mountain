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
/// 管理应用主题。RequestedTheme=Default 跟随系统，显式选择时设 Light/Dark。
/// 主题偏好持久化由设置层负责（本期先内存态，后端阶段接 JSON）。
/// </summary>
public sealed class ThemeService
{
    public AppTheme Current { get; private set; } = AppTheme.System;

    /// <summary>
    /// 应用当前主题。若传入 null 使用已保存的偏好。
    /// </summary>
    public void Apply(AppTheme theme)
    {
        Current = theme;
        if (Application.Current is null)
        {
            return;
        }

        Application.Current.RequestedTheme = theme switch
        {
            AppTheme.Light => ApplicationTheme.Light,
            AppTheme.Dark => ApplicationTheme.Dark,
            _ => GetSystemTheme()
        };
    }

    /// <summary>
    /// 系统当前是亮色还是暗色。
    /// </summary>
    public ApplicationTheme GetSystemTheme()
    {
        var settings = new Windows.UI.ViewManagement.UISettings();
        var background = settings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
        // 背景接近黑 => 系统暗色
        return background.R + background.G + background.B < 128 * 3
            ? ApplicationTheme.Dark
            : ApplicationTheme.Light;
    }
}
