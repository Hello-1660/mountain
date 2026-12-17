using System.Runtime.InteropServices;
using Mountain.Interop;
using Windows.System;

namespace Mountain.Services;

/// <summary>
/// 全局热键服务：用隐藏 Win32 窗口 + 独立消息循环线程接收 WM_HOTKEY。
/// Alt+Shift+M 呼出启动台。注册失败会通过 OnRegistrationFailed 通知（不阻塞其它功能）。
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int HotKeyId = 1;

    private nint _hwnd;
    private Thread? _thread;
    private bool _disposed;

    /// <summary>热键被触发。</summary>
    public event Action? HotkeyPressed;

    /// <summary>热键注册失败（被其它程序占用等）。</summary>
    public event Action<string>? RegistrationFailed;

    /// <summary>
    /// 在独立线程上创建隐藏窗口并注册 Alt+Shift+M。
    /// </summary>
    public void Start()
    {
        if (_thread is not null)
        {
            return;
        }

        _thread = new Thread(MessageLoop)
        {
            IsBackground = true,
            Name = "Mountain.HotkeyThread"
        };
        _thread.Start();
    }

    private void MessageLoop()
    {
        var className = $"MountainHotkey_{Guid.NewGuid():N}";

        // 定义窗口过程委托（保持引用，防止 GC）
        WndProcDelegate wndProcDelegate = WndProc;
        _wndProcRef = wndProcDelegate;

        var wc = new NativeMethods.WNDCLASS
        {
            lpszClassName = className,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProcDelegate),
            hInstance = NativeMethods.GetModuleHandle(null)
        };
        NativeMethods.RegisterClass(ref wc);

        _hwnd = NativeMethods.CreateWindowEx(0, className, "Mountain Hotkey", 0,
            0, 0, 0, 0, nint.Zero, nint.Zero, nint.Zero, nint.Zero);

        if (_hwnd == nint.Zero)
        {
            RegistrationFailed?.Invoke("无法创建热键监听窗口");
            return;
        }

        var modifiers = NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT | NativeMethods.MOD_NOREPEAT;
        var vk = (uint)VirtualKey.M;
        if (!NativeMethods.RegisterHotKey(_hwnd, HotKeyId, modifiers, vk))
        {
            RegistrationFailed?.Invoke("Alt+Shift+M 注册失败，可能已被其它程序占用");
        }

        // 消息循环：持续等待 WM_HOTKEY（此前 while + PeekMessage(PM_NOREMOVE) 没消息就退出，热键失效）
        while (!_disposed)
        {
            if (NativeMethods.PeekMessage(out var msg, nint.Zero, 0, 0, 0x0001)) // PM_REMOVE
            {
                NativeMethods.TranslateMessage(ref msg);
                NativeMethods.DispatchMessage(ref msg);
            }
            else
            {
                Thread.Sleep(8);
            }
        }
    }

    // 保持委托存活
    private WndProcDelegate? _wndProcRef;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    private nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam == HotKeyId)
        {
            HotkeyPressed?.Invoke();
            return nint.Zero;
        }

        if (msg == NativeMethods.WM_CLOSE)
        {
            NativeMethods.DestroyWindow(hWnd);
            return nint.Zero;
        }

        return NativeMethods.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hwnd != nint.Zero)
        {
            NativeMethods.UnregisterHotKey(_hwnd, HotKeyId);
            NativeMethods.DestroyWindow(_hwnd);
        }
    }
}
