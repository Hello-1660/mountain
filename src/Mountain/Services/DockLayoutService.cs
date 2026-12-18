using Microsoft.UI.Xaml;
using Mountain.Interop;

namespace Mountain.Services;

/// <summary>
/// Dock 窗口层级管理：永久置底（HWND_BOTTOM）——绝不遮挡普通应用窗口；
/// 跳过任务栏/Alt+Tab，不抢焦点。定时重新压底，防止被其它操作抬起来。
/// </summary>
public sealed class DockLayoutService : IDisposable
{
    private readonly nint _hwnd;
    private readonly DispatcherTimer _timer;

    public DockLayoutService(nint hwnd)
    {
        _hwnd = hwnd;

        // 跳过任务栏 + 不抢焦点。
        // 注意：不要设置 WS_EX_LAYERED——一旦设置又没调用 SetLayeredWindowAttributes，
        // 窗口 alpha 默认为 0，会完全透明不可见。
        var exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += OnTick;
    }

    public void Start()
    {
        PinToBottom();
        _timer.Start();
    }

    private void OnTick(object? sender, object e)
    {
        PinToBottom();
    }

    /// <summary>把 Dock 压到 Z 序最底层（桌面之上、所有应用窗口之下），不激活、不动尺寸。</summary>
    public void PinToBottom()
    {
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_BOTTOM,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
