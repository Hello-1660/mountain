using Mountain.Data;

namespace Mountain.Services;

/// <summary>
/// 全局服务容器。App 启动时初始化一次，各 ViewModel / 窗口共享。
/// </summary>
public sealed class AppServices
{
    private readonly object _scanGate = new();
    private Task<CatalogFile>? _scanLoop;
    private bool _scanPending;
    private bool _scanRunning;

    public StoreService Store { get; }
    public CatalogService Catalog { get; }
    public LaunchService Launch { get; }
    public IconService Icons { get; }
    public DirectoryWatcherService Watcher { get; }
    public ThemeService Theme { get; }
    public UpdateService Updates { get; }

    /// <param name="dataDir">
    /// 可选的持久化目录覆盖（测试/验证用临时目录）；null 时使用真实 LocalState。
    /// </param>
    public AppServices(string? dataDir = null)
    {
        Store = new StoreService(dataDir);
        if (dataDir is null)
        {
            Store.TryMigrateFromLegacy();
        }

        Catalog = new CatalogService(Store);
        Launch = new LaunchService(Store);
        Icons = new IconService(Store.IconsDir);
        Watcher = new DirectoryWatcherService();
        Theme = new ThemeService();
        Updates = new UpdateService(Store);
    }

    /// <summary>
    /// 全量扫描（启动 / watcher / 周期看门狗 / 手动刷新共用入口）。多个请求自动合并：
    /// 同一时刻最多只有一个 <see cref="CatalogService.Refresh"/> 在跑（不会重叠扫描）；
    /// 扫描进行期间到达的任意多个请求只追加一次后续扫描。返回的任务在「已覆盖本次请求」
    /// 的扫描结束后完成，结果为最新目录。
    /// </summary>
    public Task<CatalogFile> ScanAsync()
    {
        lock (_scanGate)
        {
            _scanPending = true;
            if (!_scanRunning)
            {
                _scanRunning = true;
                _scanLoop = RunScanLoopAsync();
            }

            return _scanLoop!;
        }
    }

    private async Task<CatalogFile> RunScanLoopAsync()
    {
        CatalogFile? last = null;
        try
        {
            while (true)
            {
                lock (_scanGate)
                {
                    if (!_scanPending)
                    {
                        _scanRunning = false;
                        _scanLoop = null;
                        return last ?? Catalog.Load();
                    }

                    _scanPending = false;
                }

                // Refresh 本身会加 CatalogService 的锁；这里放到线程池避免阻塞调用方/UI 线程。
                last = await Task.Run(() => Catalog.Refresh()).ConfigureAwait(false);
            }
        }
        catch
        {
            lock (_scanGate)
            {
                // 异常后重置状态，下一次请求可重新开始（不要卡在 faulted 的旧任务上）。
                _scanPending = false;
                _scanRunning = false;
                _scanLoop = null;
            }

            throw;
        }
    }

    /// <summary>
    /// 收集当前仍可能被 UI 引用的图标来源：目录中全部 App（含已移除列表，供“已移除的应用”展示），
    /// 以及 Dock 固定项路径（含目录里已找不到的旧固定项，其图标来自 .lnk/exe 本身）。
    /// 多收集无害（只是多保留几个 PNG），漏收集会导致正在显示的图标被误删。
    /// </summary>
    public List<string?> CollectActiveIconSources(CatalogFile? catalog)
    {
        var sources = new List<string?>();

        if (catalog is not null)
        {
            foreach (var app in catalog.Apps)
            {
                if (!string.IsNullOrEmpty(app.IconKey))
                {
                    sources.Add(app.IconKey);
                }
            }

            foreach (var app in catalog.RemovedApps)
            {
                if (!string.IsNullOrEmpty(app.IconKey))
                {
                    sources.Add(app.IconKey);
                }
            }
        }

        try
        {
            foreach (var item in Store.LoadStore().Dock)
            {
                if (!string.IsNullOrEmpty(item.Path))
                {
                    sources.Add(item.Path);
                }
            }
        }
        catch
        {
            // 读取 store 失败时至少保留目录 App 的图标
        }

        return sources;
    }

    /// <summary>扫描成功后清理不再被引用的旧图标缓存（fail-safe：失败不影响刷新）。</summary>
    public void PruneIconCache(CatalogFile? catalog)
    {
        try
        {
            Icons.PruneUnused(CollectActiveIconSources(catalog));
        }
        catch
        {
            // 清理失败只意味着旧 PNG 暂时留着，下次再清
        }
    }

    public void StartWatching() => Watcher.Start();
}
