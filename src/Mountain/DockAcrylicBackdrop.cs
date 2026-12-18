using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Mountain;

/// <summary>
/// Dock 专用亚克力背景。
/// 默认 DesktopAcrylicBackdrop 会跟随窗口激活态，而 Dock 使用 WS_EX_NOACTIVATE 永不激活，
/// 因此系统会退回 #2C2C2C 纯色底（在圆角外露出一圈“黑框”，且看不到壁纸模糊）。
/// 这里显式把系统背景配置的 IsInputActive 固定为 true，让 DWM 亚克力始终生效。
/// </summary>
public sealed class DockAcrylicBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _configuration;
    private SystemBackdropTheme _theme = SystemBackdropTheme.Default;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);

        try
        {
            _controller = new DesktopAcrylicController();
            _controller.AddSystemBackdropTarget(target);
            AttachConfiguration(target, xamlRoot);
        }
        catch
        {
            // 极旧系统/受限会话不支持时退回窗口默认底板，不影响 Dock 使用。
            _controller = null;
        }
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        // 主题/系统设置变化时重建配置，仍强制 Dock 处于“输入活跃”状态。
        AttachConfiguration(target, xamlRoot);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        try
        {
            _controller?.RemoveSystemBackdropTarget(target);
            _controller?.Dispose();
        }
        catch
        {
            // 关闭阶段忽略 COM 释放异常
        }
        finally
        {
            _controller = null;
            _configuration = null;
        }
    }

    private void AttachConfiguration(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        if (_controller is null)
        {
            return;
        }

        var config = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
        config.IsInputActive = true;
        config.Theme = _theme;
        _configuration = config;
        _controller.SetSystemBackdropConfiguration(config);
    }

    /// <summary>让亚克力明暗跟随 Dock 自身的 ElementTheme（Dock 根元素主题，而不是系统全局主题）。</summary>
    public void SetTheme(ElementTheme theme)
    {
        _theme = theme switch
        {
            ElementTheme.Light => SystemBackdropTheme.Light,
            ElementTheme.Dark => SystemBackdropTheme.Dark,
            _ => SystemBackdropTheme.Default
        };

        if (_controller is not null && _configuration is not null)
        {
            _configuration.Theme = _theme;
            _controller.SetSystemBackdropConfiguration(_configuration);
        }
    }
}
