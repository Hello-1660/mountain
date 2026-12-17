using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Mountain.Interop;

namespace Mountain.Services;

/// <summary>
/// Dock 窗口层级与位置管理。
/// 平时浮在桌面层之上但不抢焦点；检测到前台全屏窗口（游戏/远程桌面）时自动让位，
/// 全屏退出后恢复。避免永久 WS_EX_TOPMOST 带来的异常置顶问题。
/// </summary>
public sealed class DockLayoutService : IDisposable
{
    private readonly nint _hwnd;
    private readonly DispatcherTimer _timer;
    private bool _isYielding;

    public DockLayoutService(nint hwnd)
    {
        _hwnd = hwnd;

        // 跳过任务栏 + 不抢焦点 + 分层（透明）
        var exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW
                 | NativeMethods.WS_EX_NOACTIVATE
                 | NativeMethods.WS_EX_LAYERED;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(600)
        };
        _timer.Tick += OnTick;
    }

    public void Start() => _timer.Start();

    private void OnTick(object? sender, object e)
    {
        var foreground = NativeMethods.GetForegroundWindow();
        var fullscreen = foreground != nint.Zero && IsFullscreen(foreground);

        if (fullscreen)
        {
            if (!_isYielding)
            {
                // 让位：压到 Z 序底部，不激活
                NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_BOTTOM,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                    NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                _isYielding = true;
            }
        }
        else
        {
            if (_isYielding)
            {
                Restore();
            }
        }
    }

    /// <summary>
    /// 恢复 Dock 到桌面层之上（非永久置顶，不抢焦点）。
    /// </summary>
    public void Restore()
    {
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_NOTOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
        _isYielding = false;
    }

    /// <summary>
    /// 判断窗口是否全屏（覆盖整个显示器、可见、非最小化、非自身）。
    /// </summary>
    private bool IsFullscreen(nint hwnd)
    {
        if (hwnd == _hwnd || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
        {
            return false;
        }

        // 排除系统壳层窗口
        var sb = new System.Text.StringBuilder(256);
        NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
        var cls = sb.ToString();
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd")
        {
            return false;
        }

        if (!NativeMethods.GetWindowRect(hwnd, out var wr))
        {
            return false;
        }

        var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var mi = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref mi))
        {
            return false;
        }

        var m = mi.rcMonitor;
        const int tolerance = 8;
        return wr.Left <= m.Left + tolerance
            && wr.Top <= m.Top + tolerance
            && wr.Right >= m.Right - tolerance
            && wr.Bottom >= m.Bottom - tolerance;
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
