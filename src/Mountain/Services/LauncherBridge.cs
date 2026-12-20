using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Mountain.Services;

/// <summary>启动台进程的命令行参数。</summary>
internal sealed class LauncherStartupOptions
{
    public bool IsLauncherProcess { get; init; }
    public string InitialCommand { get; init; } = "show";
    public int? OwnerPid { get; init; }
}

/// <summary>
/// 常驻 Dock 进程与按需启动的启动台进程之间的轻量通道。
///
/// 启动台窗口关闭时必须真正退出整个进程：WinUI 3 的窗口/视觉树在进程内关闭或隐藏复用后，
/// 原生内存不会完整归还；退出进程则由系统收回该进程全部用户态、图形和 XAML 资源。
/// 管道只传很短的界面命令，不传业务数据；数据仍通过原来的 LocalState 文件交换。
/// </summary>
internal sealed class LauncherBridge : IDisposable
{
    public const int UpdateExitCode = 42;
    private const string LauncherSwitch = "--mountain-launcher";
    private const string InitialSwitch = "--initial";
    private const string OwnerPidSwitch = "--owner-pid";

    private readonly string _pipeName;
    private readonly object _gate = new();
    private Process? _process;
    private CancellationTokenSource? _serverCts;

    /// <summary>子进程退出；参数是退出码（UpdateExitCode 表示请求连同常驻 Dock 一起退出更新）。</summary>
    public event Action<int>? ProcessExited;

    public LauncherBridge()
    {
        _pipeName = BuildPipeName();
    }

    public static LauncherStartupOptions ParseStartupOptions(string[] args)
    {
        var isLauncher = false;
        var initial = "show";
        int? ownerPid = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case LauncherSwitch:
                    isLauncher = true;
                    break;
                case InitialSwitch when i + 1 < args.Length:
                    initial = args[++i];
                    break;
                case OwnerPidSwitch when i + 1 < args.Length &&
                                         int.TryParse(args[i + 1], NumberStyles.None,
                                             CultureInfo.InvariantCulture, out var pid):
                    ownerPid = pid;
                    i++;
                    break;
            }
        }

        return new LauncherStartupOptions
        {
            IsLauncherProcess = isLauncher,
            InitialCommand = string.IsNullOrWhiteSpace(initial) ? "show" : initial,
            OwnerPid = ownerPid
        };
    }

    /// <summary>该常驻进程当前是否有一个尚未退出的启动台子进程。</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return IsAlive(_process);
            }
        }
    }

    /// <summary>
    /// 已有启动台进程：发送命令；尚未启动：带初始命令启动子进程。
    /// 所有启动操作都串行化，避免连点 Dock/连按热键时开出多个启动台进程。
    /// </summary>
    public bool StartOrSend(string command)
    {
        Process? existing;
        lock (_gate)
        {
            existing = IsAlive(_process) ? _process : null;
            if (existing is null)
            {
                return StartProcessLocked(command);
            }
        }

        _ = SendWithRetryAsync(command);
        return true;
    }

    private bool StartProcessLocked(string command)
    {
        try
        {
            var exe = Environment.ProcessPath ??
                      Assembly.GetExecutingAssembly().Location;
            if (string.IsNullOrEmpty(exe))
            {
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = false
            };
            psi.ArgumentList.Add(LauncherSwitch);
            psi.ArgumentList.Add(InitialSwitch);
            psi.ArgumentList.Add(command);
            psi.ArgumentList.Add(OwnerPidSwitch);
            psi.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

            var process = Process.Start(psi);
            if (process is null)
            {
                return false;
            }

            _process = process;
            process.EnableRaisingEvents = true;
            process.Exited += OnChildExited;
            // 极短命的子进程可能在挂上事件前已经退出。
            if (process.HasExited)
            {
                OnChildExited(process, EventArgs.Empty);
            }
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Launcher] start failed: {ex.Message}");
            return false;
        }
    }

    private void OnChildExited(object? sender, EventArgs e)
    {
        if (sender is not Process process)
        {
            return;
        }

        var exitCode = 0;
        try
        {
            exitCode = process.ExitCode;
        }
        catch
        {
            // 退出码不可得时按普通关闭处理
        }

        var wasCurrent = false;
        lock (_gate)
        {
            if (ReferenceEquals(_process, process))
            {
                _process = null;
                wasCurrent = true;
            }
        }

        if (!wasCurrent)
        {
            return;
        }

        try
        {
            ProcessExited?.Invoke(exitCode);
        }
        catch
        {
            // 不因订阅方异常破坏进程回收
        }

        process.Dispose();
    }

    private static bool IsAlive(Process? process)
    {
        if (process is null)
        {
            return false;
        }

        try
        {
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private async Task SendWithRetryAsync(string command)
    {
        for (var attempt = 0; attempt < 18; attempt++)
        {
            if (await TrySendOnceAsync(command, 250).ConfigureAwait(false))
            {
                return;
            }

            if (!IsRunning)
            {
                return;
            }

            await Task.Delay(120).ConfigureAwait(false);
        }

        Debug.WriteLine($"[Launcher] command not delivered: {command}");
    }

    /// <summary>向已运行的启动台进程发一条命令（退出时同步等待短时间，失败则结束子进程）。</summary>
    public void SendOrClose(int timeoutMs = 1200)
    {
        Process? process;
        lock (_gate)
        {
            process = IsAlive(_process) ? _process : null;
        }

        if (process is null)
        {
            return;
        }

        try
        {
            TrySendOnceAsync("close", Math.Max(250, timeoutMs / 2)).GetAwaiter().GetResult();
            if (process.WaitForExit(timeoutMs))
            {
                return;
            }
        }
        catch
        {
            // 退到强制结束
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // 进程可能刚退出
        }
    }

    private async Task<bool> TrySendOnceAsync(string command, int timeoutMs)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".", _pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
            await client.ConnectAsync(timeoutMs).ConfigureAwait(false);
            using var writer = new StreamWriter(
                client, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
            await writer.WriteLineAsync(command).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>启动台子进程内：创建命名管道服务端并循环接收常驻进程的命令。</summary>
    public void StartServer(Action<string> onCommand)
    {
        if (_serverCts is not null)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _serverCts = cts;
        _ = Task.Run(() => ServerLoopAsync(cts.Token, onCommand));
    }

    private async Task ServerLoopAsync(CancellationToken ct, Action<string> onCommand)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    onCommand(line.Trim());
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (IOException ex)
            {
                Debug.WriteLine($"[Launcher] pipe server: {ex.Message}");
                try
                {
                    await Task.Delay(120, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private static string BuildPipeName()
    {
        var exe = Environment.ProcessPath ?? Assembly.GetExecutingAssembly().Location;
        var normalized = Path.GetFullPath(exe).ToLowerInvariant();
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
        return $"Mountain.Launcher.v1.{Process.GetCurrentProcess().SessionId}.{hash}";
    }

    public void Dispose()
    {
        try
        {
            _serverCts?.Cancel();
            _serverCts?.Dispose();
        }
        catch
        {
            // 忽略取消异常
        }
        _serverCts = null;
    }
}
