using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Mountain;

/// <summary>
/// Dock 的“纯透明”背景：给元素级 SystemBackdrop 设一个 alpha=0 的 CompositionColorBrush。
/// WinUI 3 里把 SystemBackdrop 置 null / 不设 backdrop 并不等于透明（窗口会回落到默认底板），
/// 用这个透明画刷替代亚克力后，Dock 只剩图标、时钟与横线浮在壁纸上。
/// </summary>
public sealed class DockTransparentBackdrop : SystemBackdrop
{
    // ICompositionSupportsSystemBackdrop 的 SystemBackdrop 属性类型是 Windows.UI.Composition.CompositionBrush，
    // 需要用 Windows.UI.Composition.Compositor 创建（与 WinUICommunity 的 TransparentBackdrop 同一做法）。
    private static readonly Lazy<Windows.UI.Composition.Compositor> s_compositor = new(() =>
    {
        EnsureWindowsSystemDispatcherQueueController();
        return new Windows.UI.Composition.Compositor();
    });

    private Windows.UI.Composition.CompositionColorBrush? _brush;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);

        try
        {
            _brush = s_compositor.Value.CreateColorBrush(Windows.UI.Color.FromArgb(0, 255, 255, 255));
            target.SystemBackdrop = _brush;
        }
        catch
        {
            // 极旧系统/受限会话不支持时忽略：保持无 backdrop。
            _brush = null;
        }
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);

        try
        {
            target.SystemBackdrop = null;
            _brush?.Dispose();
        }
        catch
        {
            // 关闭阶段忽略 COM 释放异常
        }
        finally
        {
            _brush = null;
        }
    }

    // Windows.UI.Composition.Compositor 需要当前线程存在 Windows.System.DispatcherQueue；
    // WinUI 3 桌面线程默认只有 Microsoft.UI.Dispatching.DispatcherQueue，这里按官方示例补建一个。
    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int Size;
        public int ThreadType;
        public int ApartmentType;
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(
        DispatcherQueueOptions options,
        [MarshalAs(UnmanagedType.IUnknown)] ref object? dispatcherQueueController);

    private static object? s_dispatcherQueueController;

    private static void EnsureWindowsSystemDispatcherQueueController()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() is not null)
        {
            return;
        }

        if (s_dispatcherQueueController is not null)
        {
            return;
        }

        var options = new DispatcherQueueOptions
        {
            Size = Marshal.SizeOf<DispatcherQueueOptions>(),
            ThreadType = 2,      // DQTYPE_THREAD_CURRENT
            ApartmentType = 2    // DQTAT_COM_STA
        };
        _ = CreateDispatcherQueueController(options, ref s_dispatcherQueueController);
    }
}
