namespace Mountain.Services;

/// <summary>
/// 增量监听开始菜单/桌面目录变化（安装/卸载/改快捷方式即时感知）。
/// 底层为 ReadDirectoryChangesW（.NET FileSystemWatcher 封装）。
/// 批量安装时节流（800ms 静默后触发一次全量重扫），避免连续触发。
/// watcher 缓冲区溢出/内部错误（Error 事件）同样按「有变化」调度一次重扫兜底；
/// 更彻底的兜底由 App 的周期看门狗负责（最长 MaxCacheAge）。
/// 所有回调可能来自线程池线程：内部状态全部加锁，事件在锁外触发。
/// </summary>
public sealed class DirectoryWatcherService : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly int _throttleMs;
    private readonly object _gate = new();
    private Timer? _throttleTimer;
    private bool _started;
    private bool _disposed;

    /// <summary>目录发生变化（已节流）。UI/扫描层订阅后重扫（可能在任意线程触发）。</summary>
    public event Action? Changed;

    public DirectoryWatcherService(int throttleMs = 800)
    {
        _throttleMs = Math.Max(0, throttleMs);
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed)
            {
                return;
            }
            _started = true;
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        var dirs = new[]
        {
            Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs"),
            Path.Combine(programData, @"Microsoft\Windows\Start Menu\Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        };

        foreach (var dir in dirs.Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            try
            {
                var watcher = new FileSystemWatcher(dir, "*.lnk")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                    // 默认 8KB 缓冲在批量安装/复制时容易溢出；扩大缓冲降低漏事件概率，溢出仍由 Error 兜底。
                    InternalBufferSize = 64 * 1024
                };
                watcher.Created += OnChanged;
                watcher.Deleted += OnChanged;
                watcher.Renamed += OnChanged;
                watcher.Error += OnError;
                watcher.EnableRaisingEvents = true;

                lock (_gate)
                {
                    if (_disposed)
                    {
                        watcher.Dispose();
                        return;
                    }
                    _watchers.Add(watcher);
                }
            }
            catch
            {
                // 单个目录监听失败不影响其它；周期看门狗仍会兜底。
            }
        }
    }

    private void OnChanged(object sender, FileSystemEventArgs e) => ScheduleChange();

    /// <summary>
    /// 缓冲区溢出、目录被删除/重建等内部错误：事件可能已丢失，调度一次全量重扫兜底。
    /// </summary>
    private void OnError(object sender, ErrorEventArgs e) => ScheduleChange();

    private void ScheduleChange()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            // 防抖：每次新事件都重置计时器；连续安装期间只在静默 _throttleMs 后触发一次扫描。
            _throttleTimer?.Dispose();

            // 计时器把自己作为 state 传给回调：回调若在锁上等待期间被新事件取代，
            // 可通过 ReferenceEquals 识别出「我已不是当前计时器」，绝不误清/提前触发新计时器。
            Timer? timer = null;
            timer = new Timer(_ => OnThrottleElapsed(timer), null, Timeout.Infinite, Timeout.Infinite);
            _throttleTimer = timer;
            timer.Change(_throttleMs, Timeout.Infinite);
        }
    }

    private void OnThrottleElapsed(object? state)
    {
        Timer? firedTimer = state as Timer;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            // 只有仍是当前一代的计时器才允许触发 Changed；已被新事件取代的旧回调直接丢弃
            // （新计时器会从新事件起完整防抖 _throttleMs），避免在批量安装中途提前扫描。
            if (firedTimer is null || !ReferenceEquals(_throttleTimer, firedTimer))
            {
                return;
            }

            _throttleTimer = null;
            firedTimer.Dispose();
        }

        try
        {
            Changed?.Invoke();
        }
        catch
        {
            // 订阅方异常不能掀翻 watcher 回调线程；扫描失败由下一轮变化/看门狗重试。
        }
    }

    public void Dispose()
    {
        List<FileSystemWatcher> watchers;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _throttleTimer?.Dispose();
            _throttleTimer = null;
            watchers = new List<FileSystemWatcher>(_watchers);
            _watchers.Clear();
        }

        foreach (var watcher in watchers)
        {
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Created -= OnChanged;
                watcher.Deleted -= OnChanged;
                watcher.Renamed -= OnChanged;
                watcher.Error -= OnError;
                watcher.Dispose();
            }
            catch
            {
                // 忽略单个 watcher 的释放异常
            }
        }
    }
}
