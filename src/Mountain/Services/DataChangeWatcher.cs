namespace Mountain.Services;

/// <summary>
/// 监听 store.json / catalog.json 的外部修改。启动台拆为独立进程后，设置页写盘、主进程扫描、
/// 启动台内刷新目录等都需要跨进程通知；这里只负责轻量通知，业务数据仍以磁盘原子写为准。
/// </summary>
internal sealed class DataChangeWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly string _storeName;
    private readonly string _catalogName;
    private readonly Action _onStoreChanged;
    private readonly Action _onCatalogChanged;
    private readonly object _gate = new();
    private Timer? _debounce;
    private int _storePending;
    private int _catalogPending;
    private bool _disposed;

    public DataChangeWatcher(string storePath, string catalogPath,
        Action onStoreChanged, Action onCatalogChanged)
    {
        _storeName = Path.GetFileName(storePath);
        _catalogName = Path.GetFileName(catalogPath);
        _onStoreChanged = onStoreChanged;
        _onCatalogChanged = onCatalogChanged;

        var dir = Path.GetDirectoryName(storePath) ?? AppEnvironment.LocalDataDirectory;
        Directory.CreateDirectory(dir);
        _watcher = new FileSystemWatcher(dir)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite |
                           NotifyFilters.Size | NotifyFilters.CreationTime
        };
        _watcher.Changed += OnChanged;
        _watcher.Created += OnChanged;
        _watcher.Renamed += OnRenamed;
    }

    public void Start() => _watcher.EnableRaisingEvents = true;

    private void OnChanged(object sender, FileSystemEventArgs e) => Mark(e.Name);

    private void OnRenamed(object sender, RenamedEventArgs e) => Mark(e.Name);

    private void Mark(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        var isStore = string.Equals(name, _storeName, StringComparison.OrdinalIgnoreCase);
        var isCatalog = !isStore &&
                        string.Equals(name, _catalogName, StringComparison.OrdinalIgnoreCase);
        if (!isStore && !isCatalog)
        {
            return;
        }

        if (isStore)
        {
            Interlocked.Exchange(ref _storePending, 1);
        }
        else
        {
            Interlocked.Exchange(ref _catalogPending, 1);
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _debounce ??= new Timer(OnDebounce, null, Timeout.Infinite, Timeout.Infinite);
            _debounce.Change(160, Timeout.Infinite);
        }
    }

    private void OnDebounce(object? state)
    {
        var store = Interlocked.Exchange(ref _storePending, 0) == 1;
        var catalog = Interlocked.Exchange(ref _catalogPending, 0) == 1;
        if (store)
        {
            try { _onStoreChanged(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[DataWatcher] store: {ex.Message}"); }
        }

        if (catalog)
        {
            try { _onCatalogChanged(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[DataWatcher] catalog: {ex.Message}"); }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _debounce?.Dispose();
            _debounce = null;
        }

        try
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
        }
        catch
        {
            // 忽略关闭异常
        }
    }
}
