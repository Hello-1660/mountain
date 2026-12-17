using System.Text.Json;
using Mountain.Data;

namespace Mountain.Services;

/// <summary>
/// JSON 仓储：读写 store/catalog/usage，原子写防半截文件，损坏兜底默认值。
/// 首次启动从旧版 Tauri 目录迁移（LegacyMigrator）。
/// </summary>
public sealed class StoreService
{
    /// <summary>任一存储文件发生变化（Dock 等监听者据此刷新）。</summary>
    public event Action? Changed;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _dataDir;

    public string StorePath => Path.Combine(_dataDir, "store.json");
    public string CatalogPath => Path.Combine(_dataDir, "catalog.json");
    public string UsagePath => Path.Combine(_dataDir, "usage.json");
    public string IconsDir => Path.Combine(_dataDir, "icons");

    public StoreService(string? dataDir = null)
    {
        // MSIX 打包应用下 Environment.GetFolderPath(LocalApplicationData) 会被重定向，
        // 写进去的数据进程重启后读不到。必须用 WinRT ApplicationData.LocalFolder 才是
        // 真实持久目录（%LOCALAPPDATA%\Packages\<PFN>\LocalState）。
        _dataDir = dataDir ?? Windows.Storage.ApplicationData.Current.LocalFolder.Path;
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(IconsDir);

        // 一次性迁移：把此前误写到被重定向目录的数据搬到真实持久目录
        if (dataDir is null)
        {
            MigrateFromRedirectedDir();
        }
    }

    private void MigrateFromRedirectedDir()
    {
        try
        {
            var legacy = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Mountain");
            if (string.Equals(legacy, _dataDir, StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(legacy))
            {
                return;
            }

            foreach (var name in new[] { "store.json", "catalog.json", "usage.json" })
            {
                var src = Path.Combine(legacy, name);
                var dst = Path.Combine(_dataDir, name);
                if (File.Exists(src) && !File.Exists(dst))
                {
                    File.Copy(src, dst, overwrite: false);
                }
            }
        }
        catch
        {
            // 迁移失败不影响启动
        }
    }

    #region 通用读写

    private static T ReadOrNew<T>(string path) where T : new()
    {
        try
        {
            if (!File.Exists(path))
            {
                return new T();
            }

            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? new T();
        }
        catch
        {
            // 损坏兜底：返回默认值，不整份丢弃后续可重写
            return new T();
        }
    }

    private void WriteAtomic<T>(string path, T value)
    {
        var temp = path + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(value, JsonOptions);
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
            Changed?.Invoke();
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { /* 忽略 */ }
            }
        }
    }

    #endregion

    #region Store

    public StoreFile LoadStore() => ReadOrNew<StoreFile>(StorePath);

    public void SaveStore(StoreFile store) => WriteAtomic(StorePath, store);

    /// <summary>新建自定义分组（可指定图标字形）。</summary>
    public string CreateGroup(string name, string? icon = null)
    {
        var store = LoadStore();
        var id = "group-" + Guid.NewGuid().ToString("N")[..8];
        store.Groups.Add(new GroupDto { Id = id, Name = name, Icon = icon, Paths = new List<string>() });
        SaveStore(store);
        return id;
    }

    /// <summary>重命名自定义分组（name / icon 传 null 表示该项不改）。</summary>
    public void RenameGroup(string id, string name, string? icon = null)
    {
        var store = LoadStore();
        var group = store.Groups.FirstOrDefault(g => g.Id == id);
        if (group is not null && !id.StartsWith("mountain-", StringComparison.Ordinal))
        {
            group.Name = name;
            if (icon is not null)
            {
                group.Icon = icon;
            }
            SaveStore(store);
        }
    }

    /// <summary>删除自定义分组（内置分组不可删）。</summary>
    public bool DeleteGroup(string id)
    {
        if (id.StartsWith("mountain-", StringComparison.Ordinal))
        {
            return false;
        }

        var store = LoadStore();
        var group = store.Groups.FirstOrDefault(g => g.Id == id);
        if (group is null)
        {
            return false;
        }

        store.Groups.Remove(group);
        SaveStore(store);
        return true;
    }

    /// <summary>把条目加入分组（去重）。</summary>
    public void AddToGroup(string groupId, string entryId)
    {
        var store = LoadStore();
        var group = store.Groups.FirstOrDefault(g => g.Id == groupId);
        if (group is not null && !group.Paths.Contains(entryId, StringComparer.OrdinalIgnoreCase))
        {
            group.Paths.Add(entryId);
            SaveStore(store);
        }
    }

    /// <summary>把条目从分组移出。</summary>
    public void RemoveFromGroup(string groupId, string entryId)
    {
        var store = LoadStore();
        var group = store.Groups.FirstOrDefault(g => g.Id == groupId);
        if (group is not null && group.Paths.RemoveAll(p =>
                string.Equals(p, entryId, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            SaveStore(store);
        }
    }

    #endregion

    #region Catalog

    public CatalogFile LoadCatalog() => ReadOrNew<CatalogFile>(CatalogPath);

    public void SaveCatalog(CatalogFile catalog) => WriteAtomic(CatalogPath, catalog);

    #endregion

    #region Usage

    public UsageFile LoadUsage() => ReadOrNew<UsageFile>(UsagePath);

    public void SaveUsage(UsageFile usage) => WriteAtomic(UsagePath, usage);

    /// <summary>记录一次启动：次数 +1，更新时间，最近记录上限 40。</summary>
    public void RecordLaunch(string entryId)
    {
        var file = LoadUsage();
        var entry = file.Entries.FirstOrDefault(e => e.Id == entryId);
        if (entry is null)
        {
            entry = new UsageEntryDto { Id = entryId };
            file.Entries.Add(entry);
        }

        entry.Count++;
        entry.Last = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // 最近使用：按时间保留前 40
        file.Entries = file.Entries
            .OrderByDescending(e => e.Last)
            .Take(40)
            .ToList();

        SaveUsage(file);
    }

    /// <summary>删除单条使用记录。</summary>
    public void RemoveUsage(string entryId)
    {
        var file = LoadUsage();
        file.Entries.RemoveAll(e => e.Id == entryId);
        SaveUsage(file);
    }

    /// <summary>清空所有使用记录。</summary>
    public void ClearUsage() => SaveUsage(new UsageFile());

    #endregion

    #region 首次迁移

    /// <summary>
    /// 首次启动时从旧版 Tauri 数据目录迁移。旧目录不存在或已迁移则跳过。
    /// 旧文件保留不删除（可回滚）。返回是否执行了迁移。
    /// </summary>
    public bool TryMigrateFromLegacy()
    {
        if (File.Exists(StorePath))
        {
            return false; // 已有新数据，不重复迁移
        }

        var legacyDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "com.mountain.launcher");

        if (!Directory.Exists(legacyDir))
        {
            return false;
        }

        var migrated = false;

        // 旧 store.json -> 新 store.json（路径即 Id，AUMID 缺失留空，扫描后补填）
        var legacyStore = Path.Combine(legacyDir, "store.json");
        if (File.Exists(legacyStore))
        {
            try
            {
                var json = File.ReadAllText(legacyStore);
                using var doc = JsonDocument.Parse(json);
                var store = new StoreFile();
                var root = doc.RootElement;

                if (root.TryGetProperty("dock", out var dock) && dock.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in dock.EnumerateArray())
                    {
                        var path = item.TryGetProperty("path", out var p) ? p.GetString() : null;
                        var title = item.TryGetProperty("title", out var t) ? t.GetString() : null;
                        if (!string.IsNullOrEmpty(path))
                        {
                            store.Dock.Add(new DockItemDto
                            {
                                Id = path.ToLowerInvariant(),
                                Path = path,
                                Title = title ?? string.Empty
                            });
                        }
                    }
                }

                if (root.TryGetProperty("groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
                {
                    foreach (var g in groups.EnumerateArray())
                    {
                        var id = g.TryGetProperty("id", out var gi) ? gi.GetString() : null;
                        var name = g.TryGetProperty("name", out var gn) ? gn.GetString() : null;
                        var paths = g.TryGetProperty("paths", out var gp) && gp.ValueKind == JsonValueKind.Array
                            ? gp.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
                            : new List<string>();
                        if (!string.IsNullOrEmpty(id))
                        {
                            store.Groups.Add(new GroupDto { Id = id, Name = name ?? id, Paths = paths });
                        }
                    }
                }

                if (root.TryGetProperty("aliases", out var aliases) && aliases.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in aliases.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            store.Aliases[prop.Name.ToLowerInvariant()] = prop.Value.GetString() ?? string.Empty;
                        }
                    }
                }

                SaveStore(store);
                migrated = true;
            }
            catch
            {
                // 迁移失败不影响启动，留空数据
            }
        }

        // 旧 usage.json -> 新 usage.json
        var legacyUsage = Path.Combine(legacyDir, "usage.json");
        if (File.Exists(legacyUsage))
        {
            try
            {
                var json = File.ReadAllText(legacyUsage);
                using var doc = JsonDocument.Parse(json);
                var usage = new UsageFile();
                if (doc.RootElement.TryGetProperty("entries", out var entries) &&
                    entries.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in entries.EnumerateArray())
                    {
                        var id = e.TryGetProperty("path", out var p) ? p.GetString()
                            : e.TryGetProperty("id", out var i) ? i.GetString() : null;
                        if (string.IsNullOrEmpty(id))
                        {
                            continue;
                        }

                        usage.Entries.Add(new UsageEntryDto
                        {
                            Id = id.ToLowerInvariant(),
                            Count = e.TryGetProperty("count", out var c) ? c.GetInt32() : 0,
                            Last = e.TryGetProperty("last", out var l) ? l.GetInt64() : 0
                        });
                    }
                }

                SaveUsage(usage);
                migrated = true;
            }
            catch
            {
                // 忽略
            }
        }

        return migrated;
    }

    #endregion
}
