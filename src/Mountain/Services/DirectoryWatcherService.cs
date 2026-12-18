namespace Mountain.Services;

/// <summary>
/// 增量监听开始菜单目录变化（安装/卸载软件即时感知）。
/// 底层为 ReadDirectoryChangesW（.NET FileSystemWatcher 封装）。
/// 批量安装时节流，避免连续触发全量重建。
/// </summary>
public sealed class DirectoryWatcherService : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly int _throttleMs;
    private Timer? _throttleTimer;

    /// <summary>目录发生变化（已节流）。UI/扫描层订阅后重扫。</summary>
    public event Action? Changed;

    public DirectoryWatcherService(int throttleMs = 800)
    {
        _throttleMs = throttleMs;
    }

    public void Start()
    {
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
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite
                };
                watcher.Created += OnChanged;
                watcher.Deleted += OnChanged;
                watcher.Renamed += OnChanged;
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch
            {
                // 单个目录监听失败不影响其它
            }
        }
    }

    private void OnChanged(object sender, FileSystemEventArgs e) => ScheduleChange();

    private void ScheduleChange()
    {
        _throttleTimer?.Dispose();
        _throttleTimer = new Timer(_ =>
        {
            Changed?.Invoke();
        }, null, _throttleMs, Timeout.Infinite);
    }

    public void Dispose()
    {
        _throttleTimer?.Dispose();
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        _watchers.Clear();
    }
}
