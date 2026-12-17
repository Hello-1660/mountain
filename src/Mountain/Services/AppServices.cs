namespace Mountain.Services;

/// <summary>
/// 全局服务容器。App 启动时初始化一次，各 ViewModel / 窗口共享。
/// </summary>
public sealed class AppServices
{
    public StoreService Store { get; }
    public CatalogService Catalog { get; }
    public LaunchService Launch { get; }
    public IconService Icons { get; }
    public DirectoryWatcherService Watcher { get; }
    public ThemeService Theme { get; }

    public AppServices()
    {
        Store = new StoreService();
        Store.TryMigrateFromLegacy();

        Catalog = new CatalogService(Store);
        Launch = new LaunchService(Store);
        Icons = new IconService(Store.IconsDir);
        Watcher = new DirectoryWatcherService();
        Theme = new ThemeService();
    }

    /// <summary>首次扫描（异步，避免阻塞 UI）。</summary>
    public Task ScanAsync() => Task.Run(() => Catalog.Refresh());

    public void StartWatching() => Watcher.Start();
}
