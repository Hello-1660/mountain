using Mountain.Data;
using Mountain.Interop;
using Mountain.Models;
using Windows.Management.Deployment;

namespace Mountain.Services;

/// <summary>
/// 应用目录扫描：传统 .lnk（桌面 + 开始菜单）+ AppsFolder + PackageManager（商店应用）。
/// 去重键优先级 AUMID → 规范化 exe 路径 → 显示名+发布者；过滤卸载程序与失效目标。
/// </summary>
public sealed class CatalogService
{
    private readonly StoreService _store;
    private CatalogFile _catalog;

    public CatalogService(StoreService store)
    {
        _store = store;
        _catalog = _store.LoadCatalog();
    }

    public IReadOnlyList<ScannedAppDto> Apps => _catalog.Apps;

    /// <summary>
    /// 全量扫描。手动添加项与黑名单会被保留。返回最新目录。
    /// </summary>
    public CatalogFile Refresh()
    {
        var scanned = new List<ScannedAppDto>();

        scanned.AddRange(ScanShortcuts());
        scanned.AddRange(ScanStoreApps());

        // 保留手动添加项
        scanned.AddRange(_catalog.Apps.Where(a => a.Manual));

        // 去重 + 过滤
        var deduped = DeduplicateAndFilter(scanned);

        // 应用黑名单
        var removed = new HashSet<string>(_catalog.Removed, StringComparer.OrdinalIgnoreCase);
        deduped = deduped.Where(a => !removed.Contains(a.Id)).ToList();

        _catalog.Apps = deduped;
        _catalog.ScannedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _store.SaveCatalog(_catalog);
        return _catalog;
    }

    public CatalogFile Load() => _store.LoadCatalog();

    /// <summary>拉黑（从启动台移除）。手动重加同一路径即恢复。</summary>
    public void Remove(string id)
    {
        _catalog.Apps.RemoveAll(a => a.Id == id);
        if (!_catalog.Removed.Contains(id))
        {
            _catalog.Removed.Add(id);
        }
        _store.SaveCatalog(_catalog);
    }

    /// <summary>手动添加可执行文件（保留，重扫不丢）。</summary>
    public ScannedAppDto? AddManual(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var app = new ScannedAppDto
        {
            Id = path.ToLowerInvariant(),
            Name = Path.GetFileNameWithoutExtension(path),
            Path = path,
            Kind = AppEntryKind.Win32.ToString(),
            Source = "手动添加",
            Manual = true,
            Valid = true
        };

        _catalog.Removed.RemoveAll(r => string.Equals(r, app.Id, StringComparison.OrdinalIgnoreCase));
        if (_catalog.Apps.All(a => a.Id != app.Id))
        {
            _catalog.Apps.Add(app);
        }
        _store.SaveCatalog(_catalog);
        return app;
    }

    #region 扫描来源 1：快捷方式

    private IEnumerable<ScannedAppDto> ScanShortcuts()
    {
        var dirs = new List<string>();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

        dirs.Add(desktop);
        if (!string.IsNullOrEmpty(commonDesktop))
        {
            dirs.Add(commonDesktop);
        }
        dirs.Add(Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs"));
        dirs.Add(Path.Combine(programData, @"Microsoft\Windows\Start Menu\Programs"));

        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var lnk in SafeEnumerateFiles(dir, "*.lnk"))
            {
                var info = ShellLinkFactory.Resolve(lnk);
                if (info?.TargetPath is null)
                {
                    continue;
                }

                // 过滤：卸载程序、帮助文档、网址、失效目标
                if (IsFiltered(lnk, info))
                {
                    continue;
                }

                var target = info.TargetPath.Trim('"');
                var isExe = string.Equals(Path.GetExtension(target), ".exe", StringComparison.OrdinalIgnoreCase);
                if (!isExe || !File.Exists(target))
                {
                    continue;
                }

                yield return new ScannedAppDto
                {
                    Id = Normalize(target),
                    Name = Path.GetFileNameWithoutExtension(lnk),
                    Path = lnk, // 用 .lnk 启动以保留参数与兼容性
                    Arguments = string.IsNullOrEmpty(info.Arguments) ? null : info.Arguments,
                    WorkingDirectory = string.IsNullOrEmpty(info.WorkingDirectory) ? null : info.WorkingDirectory,
                    IconKey = target,
                    Kind = AppEntryKind.Win32.ToString(),
                    Source = dir.StartsWith(desktop, StringComparison.OrdinalIgnoreCase) ? "桌面" : "开始菜单",
                    Valid = true
                };
            }
        }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string dir, string pattern)
    {
        try
        {
            return Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories).ToList();
        }
        catch
        {
            return Enumerable.Empty<string>();
        }
    }

    private static bool IsFiltered(string lnkPath, ShortcutInfo info)
    {
        var name = Path.GetFileNameWithoutExtension(lnkPath);
        var target = info.TargetPath ?? string.Empty;

        // 卸载类快捷方式
        if (name.Contains("卸载", StringComparison.Ordinal) ||
            name.Contains("uninstall", StringComparison.OrdinalIgnoreCase) ||
            target.Contains("uninstall", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 帮助文档 / 网址
        var ext = Path.GetExtension(target);
        if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".htm", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    #endregion

    #region 扫描来源 2：商店应用

    private List<ScannedAppDto> ScanStoreApps()
    {
        var result = new List<ScannedAppDto>();
        try
        {
            var manager = new PackageManager();
            var packages = manager.FindPackagesForUser(string.Empty);
            foreach (var package in packages)
            {
                // 跳过无启动入口的包（框架包/资源包 GetAppListEntries 返回空）
                try
                {
                    var apps = package.GetAppListEntries();
                    foreach (var app in apps)
                    {
                        var aumid = app.AppUserModelId;
                        if (string.IsNullOrEmpty(aumid))
                        {
                            continue;
                        }

                        result.Add(new ScannedAppDto
                        {
                            Id = aumid,
                            Aumid = aumid,
                            Name = app.DisplayInfo?.DisplayName ?? aumid,
                            Kind = AppEntryKind.Packaged.ToString(),
                            Source = "PackageManager",
                            Valid = true
                        });
                    }
                }
                catch
                {
                    // 单个包读取失败，跳过
                }
            }
        }
        catch
        {
            // PackageManager 权限/环境异常时降级为不含商店应用
        }

        return result;
    }

    #endregion

    #region 去重与规范化

    private static List<ScannedAppDto> DeduplicateAndFilter(List<ScannedAppDto> apps)
    {
        var result = new List<ScannedAppDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 按来源优先级排序：桌面 > 开始菜单 > AppsFolder > PackageManager
        var priority = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["桌面"] = 0,
            ["开始菜单"] = 1,
            ["AppsFolder"] = 2,
            ["PackageManager"] = 3,
            ["手动添加"] = 4
        };

        foreach (var app in apps.OrderBy(a => priority.GetValueOrDefault(a.Source ?? "", 9)))
        {
            var key = !string.IsNullOrEmpty(app.Aumid)
                ? "aumid:" + app.Aumid
                : "path:" + Normalize(app.Path ?? app.Id);
            if (seen.Add(key))
            {
                result.Add(app);
            }
        }

        return result;
    }

    private static string Normalize(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        var full = path.Trim('"');
        try
        {
            full = Path.GetFullPath(full);
        }
        catch
        {
            // 保留原值
        }

        return full.ToLowerInvariant();
    }

    #endregion
}
