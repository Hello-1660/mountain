using Mountain.Data;
using Mountain.Interop;
using Mountain.Models;
using Windows.Management.Deployment;

namespace Mountain.Services;

/// <summary>
/// 应用目录扫描：传统 .lnk（桌面 + 开始菜单）+ AppsFolder + PackageManager（商店应用）。
///
/// 身份/去重（<see cref="CatalogIdentity"/>）：
/// - 商店应用按 AUMID（大小写不敏感）一行；AUMID 目标快捷方式（如 ChatGPT.lnk）也是候选，
///   归到同一 AUMID 行；
/// - 传统程序按规范化目标 exe（展开环境变量、解析符号链接/8.3 名、小写）一行，多个快捷方式只留优先级最高者
///   （桌面 &gt; 开始菜单 &gt; AppsFolder &gt; PackageManager &gt; 手动添加）。
///
/// 黑名单/已移除：
/// - Refresh 先扫描全部候选，再把旧 Removed / RemovedApps（exe id、lnk 路径、AUMID）迁移为规范候选详情，
///   填充 RemovedApps；匹配不到候选的旧 id 以文件名友好名保留并继续生效；
/// - Restore 清掉指向同一应用的所有黑名单别名后重扫，确认应用真的回到 Apps 才返回 true，否则回滚。
///
/// store 引用迁移（<see cref="CatalogReferenceMigrator"/>）在扫描后、保存目录前完成并只在有变化时保存，
/// 因此 CatalogChanged 到达 UI 时 store 已是迁移后的版本。
/// </summary>
public sealed class CatalogService
{
    private const string SourceDesktop = "桌面";
    private const string SourceStartMenu = "开始菜单";
    private const string SourceAppsFolder = "AppsFolder";
    private const string SourcePackageManager = "PackageManager";
    private const string SourceManual = "手动添加";

    private static readonly Dictionary<string, int> SourcePriority = new(StringComparer.OrdinalIgnoreCase)
    {
        [SourceDesktop] = 0,
        [SourceStartMenu] = 1,
        [SourceAppsFolder] = 2,
        [SourcePackageManager] = 3,
        [SourceManual] = 4
    };

    private readonly StoreService _store;
    private readonly object _gate = new();
    private CatalogFile _catalog;

    public CatalogService(StoreService store)
    {
        _store = store;
        _catalog = _store.LoadCatalog();
    }

    public IReadOnlyList<ScannedAppDto> Apps => _catalog.Apps;

    /// <summary>
    /// 缓存是否过期（委托给 <see cref="CatalogCachePolicy"/>，供 App 周期看门狗使用）。
    /// 不取 _gate：Refresh 以整体替换 <see cref="_catalog"/> 引用的方式提交，读取方总是看到完整快照。
    /// </summary>
    public bool IsStale(TimeSpan maxAge) =>
        CatalogCachePolicy.IsStale(_catalog, DateTimeOffset.UtcNow, maxAge);

    /// <summary>
    /// 全量扫描。手动添加项与黑名单会被保留。返回最新目录。
    /// </summary>
    public CatalogFile Refresh()
    {
        lock (_gate)
        {
            return RefreshCore();
        }
    }

    public CatalogFile Load() => _store.LoadCatalog();

    /// <summary>从启动台移除：加入黑名单，同时保留应用详情供“已移除的应用”查看/恢复。</summary>
    public void Remove(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        lock (_gate)
        {
            var key = id.Trim();
            var app = _catalog.Apps.FirstOrDefault(a => string.Equals(a.Id, key, StringComparison.OrdinalIgnoreCase))
                      ?? _catalog.Apps.FirstOrDefault(a => CatalogIdentity.SameTargetIdentity(a.Id, key));

            var canonicalId = app?.Id ?? CatalogIdentity.CanonicalizeReference(key);
            if (canonicalId.Length == 0)
            {
                return;
            }

            _catalog.Apps.RemoveAll(a => string.Equals(a.Id, canonicalId, StringComparison.OrdinalIgnoreCase));
            if (app is not null && !_catalog.RemovedApps.Any(r => string.Equals(r.Id, canonicalId, StringComparison.OrdinalIgnoreCase)))
            {
                _catalog.RemovedApps.RemoveAll(r => string.Equals(r.Id, canonicalId, StringComparison.OrdinalIgnoreCase));
                _catalog.RemovedApps.Add(CatalogIdentity.Clone(app));
            }

            if (!_catalog.Removed.Contains(canonicalId, StringComparer.OrdinalIgnoreCase))
            {
                _catalog.Removed.Add(canonicalId);
            }

            _store.SaveCatalog(_catalog);
        }
    }

    /// <summary>列出已移除的应用（含旧版只有 id 黑名单的兜底占位，名称为文件名而非整条路径）。</summary>
    public IReadOnlyList<ScannedAppDto> GetRemovedApps()
    {
        lock (_gate)
        {
            var list = new List<ScannedAppDto>(_catalog.RemovedApps);
            var known = new HashSet<string>(list.Select(a => a.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var id in _catalog.Removed)
            {
                if (known.Add(id))
                {
                    list.Add(CreatePlaceholder(id, id));
                }
            }

            return list;
        }
    }

    /// <summary>
    /// 把已移除的应用重新加回启动台：清除指向同一应用的所有黑名单别名/墓碑，重新扫描并确认应用真的回到
    /// <see cref="Apps"/> 才返回 true；应用不可用（未安装/旧黑名单无候选）时回滚移除状态并返回 false。
    /// 兼容旧版只有 exe id 的黑名单与已移除的手动添加项。
    /// </summary>
    public bool Restore(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        lock (_gate)
        {
            var prior = _catalog;
            var oldRemoved = prior.Removed.ToList();
            var oldRemovedApps = prior.RemovedApps.Select(CatalogIdentity.Clone).ToList();

            // 先扫描一次候选，建立旧引用 → 规范 id 的索引；随后的 RefreshCore 复用这份候选。
            var candidates = CollectCandidates(prior);
            var allWinners = DeduplicateApps(candidates);
            var index = CatalogReferenceIndex.Build(candidates, allWinners, prior);

            var key = id.Trim();
            var resolvedId = index.Resolve(key);
            var targetKey = resolvedId ?? CatalogIdentity.CanonicalizeReference(key);
            if (targetKey.Length == 0)
            {
                return false;
            }

            bool SameRef(string? reference)
            {
                if (string.IsNullOrWhiteSpace(reference))
                {
                    return false;
                }

                var r = reference.Trim();
                if (string.Equals(r, key, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var rr = index.Resolve(r) ?? CatalogIdentity.CanonicalizeReference(r);
                return string.Equals(rr, targetKey, StringComparison.OrdinalIgnoreCase);
            }

            // 清掉所有指向同一应用的黑名单别名（旧 lnk 路径、大小写变体、AUMID、重复墓碑）。
            _catalog.Removed.RemoveAll(r => SameRef(r));
            _catalog.RemovedApps.RemoveAll(r =>
                SameRef(r.Id) || SameRef(r.Path) || SameRef(r.TargetPath) || SameRef(r.Aumid));

            CatalogFile refreshed;
            try
            {
                refreshed = RefreshCore(candidates);
            }
            catch
            {
                // 扫描/保存异常：恢复移除状态，避免用户资产丢失。
                _catalog.Removed = oldRemoved;
                _catalog.RemovedApps = oldRemovedApps;
                try { _store.SaveCatalog(_catalog); } catch { /* 保留内存态 */ }
                throw;
            }

            var present = refreshed.Apps.Any(a => SameRef(a.Id));
            if (present)
            {
                return true;
            }

            // 不可用：回滚移除状态（黑名单 + 墓碑），保持“已移除的应用”列表不丢。
            _catalog.Removed = oldRemoved;
            _catalog.RemovedApps = oldRemovedApps;
            _store.SaveCatalog(_catalog);
            return false;
        }
    }

    /// <summary>手动添加可执行文件（保留，重扫不丢）。</summary>
    public ScannedAppDto? AddManual(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string full;
        try
        {
            full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
        }
        catch
        {
            return null;
        }

        if (!File.Exists(full))
        {
            return null;
        }

        var seed = new ScannedAppDto
        {
            Id = full.ToLowerInvariant(),
            Name = Path.GetFileNameWithoutExtension(full),
            Path = full,
            Kind = AppEntryKind.Win32.ToString(),
            Source = SourceManual,
            Manual = true,
            Valid = true
        };

        var app = BuildManualCandidate(seed);
        if (app is null)
        {
            return null;
        }

        lock (_gate)
        {
            var prior = _catalog;

            // 轻量索引：当前目录 + 墓碑 + 这次手动项；用于按规范 id / 别名清理同一应用的黑名单。
            var candidates = prior.Apps.Concat(prior.RemovedApps)
                .Where(a => a is not null)
                .Select(CatalogIdentity.Clone)
                .ToList();
            candidates.Add(CatalogIdentity.Clone(app));
            var winners = DeduplicateApps(candidates);
            var index = CatalogReferenceIndex.Build(candidates, winners, prior);

            var canonicalId = index.Resolve(app.Id) ?? app.Id;
            bool SameRef(string? reference)
            {
                if (string.IsNullOrWhiteSpace(reference))
                {
                    return false;
                }

                if (string.Equals(reference.Trim(), app.Id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(reference.Trim(), canonicalId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                return index.SameApp(reference, app.Id);
            }

            _catalog.Removed.RemoveAll(r => SameRef(r));
            _catalog.RemovedApps.RemoveAll(r => SameRef(r.Id) || SameRef(r.Path) || SameRef(r.TargetPath) || SameRef(r.Aumid));

            var existing = _catalog.Apps.FirstOrDefault(a =>
                string.Equals(a.Id, canonicalId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a.Id, app.Id, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                _store.SaveCatalog(_catalog);
                return existing;
            }

            _catalog.Apps.Add(app);
            _store.SaveCatalog(_catalog);
            return app;
        }
    }

    #region 刷新核心

    private sealed class RemovedState
    {
        public List<string> Removed { get; init; } = new();

        public List<ScannedAppDto> RemovedApps { get; init; } = new();
    }

    /// <summary>
    /// 原子刷新：内置 _gate 由调用方持有。先扫描候选 → 建旧引用索引 → 迁移黑名单/墓碑 →
    /// 迁移 store（有变化才保存）→ 保存目录并整体替换 _catalog。
    /// </summary>
    private CatalogFile RefreshCore(IReadOnlyList<ScannedAppDto>? preCollected = null)
    {
        var prior = _catalog;

        // 1) 全部候选（去重前）：快捷方式 + 商店应用 + 手动项（含已移除的手动墓碑）。
        var candidates = preCollected is not null ? new List<ScannedAppDto>(preCollected) : CollectCandidates(prior);

        // 2) 去重（黑名单过滤之前，含被移除的应用，供墓碑填详情与旧引用映射）。
        var allWinners = DeduplicateApps(candidates);

        // 3) 旧引用索引：全部候选（含落选者 / AUMID 快捷方式）+ 上一份目录快照。
        var index = CatalogReferenceIndex.Build(candidates, allWinners, prior);

        // 4) 迁移黑名单/墓碑：旧 exe id、旧 lnk 路径、AUMID → 规范候选详情；无法匹配的保留友好名。
        var removedState = BuildRemovedState(prior, index);
        var blacklist = new HashSet<string>(removedState.Removed, StringComparer.OrdinalIgnoreCase);
        var apps = allWinners.Where(a => !blacklist.Contains(a.Id)).ToList();

        var next = new CatalogFile
        {
            Apps = apps,
            Removed = removedState.Removed,
            RemovedApps = removedState.RemovedApps,
            ScannedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Version = CatalogFile.CurrentVersion
        };

        // 5) 迁移 store 里的用户资产；只在变化时保存（SaveStore 会触发 Changed）。
        try
        {
            var store = _store.LoadStore();
            if (CatalogReferenceMigrator.Migrate(store, index))
            {
                _store.SaveStore(store);
            }
        }
        catch (Exception ex)
        {
            // store 迁移/保存失败不应让目录刷新失败（下次 Refresh 会重试迁移）。
            System.Diagnostics.Debug.WriteLine($"[Catalog] store migration failed: {ex.Message}");
        }

        // 6) 先存目录，再整体替换内存快照（保存失败时保持旧快照，避免内存/磁盘不一致）。
        _store.SaveCatalog(next);
        _catalog = next;
        return next;
    }

    /// <summary>收集全部候选（去重前），含保留的手动项与已移除的手动墓碑。</summary>
    private List<ScannedAppDto> CollectCandidates(CatalogFile prior)
    {
        var result = new List<ScannedAppDto>();

        result.AddRange(ScanShortcuts());
        result.AddRange(ScanStoreApps());

        // 手动添加项：来自当前 Apps + 已移除墓碑（这样移除后的手动项仍能在“已移除”里刷新详情/恢复）。
        var manualSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var old in prior.Apps.Concat(prior.RemovedApps))
        {
            if (old is null || !old.Manual)
            {
                continue;
            }

            var candidate = BuildManualCandidate(old);
            if (candidate is null)
            {
                continue;
            }

            // 同一手动项可能同时出现在 Apps/RemovedApps（异常旧数据），按身份只留一份。
            if (manualSeen.Add(CatalogIdentity.DedupeKey(candidate)))
            {
                result.Add(candidate);
            }
        }

        return result;
    }

    /// <summary>按来源优先级去重：同一 AUMID / 同一规范化目标 exe 只留优先级最高的一行；无目标才用名称+发布者兜底。</summary>
    private static List<ScannedAppDto> DeduplicateApps(IReadOnlyList<ScannedAppDto> apps)
    {
        var result = new List<ScannedAppDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in apps.OrderBy(a => SourcePriority.GetValueOrDefault(a.Source ?? string.Empty, 9)))
        {
            var key = CatalogIdentity.DedupeKey(app);
            if (key.Length == 0)
            {
                key = "fallback-id:" + (app.Id ?? string.Empty).Trim().ToLowerInvariant();
            }

            if (seen.Add(key))
            {
                result.Add(app);
            }
        }

        return result;
    }

    #endregion

    #region 黑名单 / 墓碑迁移

    private static RemovedState BuildRemovedState(CatalogFile prior, CatalogReferenceIndex index)
    {
        var removed = new List<string>();
        var removedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 旧墓碑详情的各引用键 → 规范 id，用于把旧 lnk 路径 / 旧 exe id 对齐到同一墓碑。
        var oldDetailByCanonical = new Dictionary<string, ScannedAppDto>(StringComparer.OrdinalIgnoreCase);
        var tombByRefKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string CanonicalizeOldDetail(ScannedAppDto d)
        {
            var resolved = index.Resolve(d.Id)
                           ?? index.Resolve(d.TargetPath)
                           ?? index.Resolve(d.Path)
                           ?? index.Resolve(d.Aumid);
            if (resolved is not null)
            {
                return index.FindApp(resolved)?.Id ?? resolved;
            }

            var fallback = !string.IsNullOrWhiteSpace(d.TargetPath)
                ? d.TargetPath!
                : (CatalogIdentity.TryGetAumid(d) ?? CatalogIdentity.TryGetTargetPath(d) ?? d.Id);
            var canonical = CatalogIdentity.CanonicalizeReference(fallback);
            return canonical.Length > 0 ? canonical : d.Id.Trim();
        }

        foreach (var d in prior.RemovedApps)
        {
            if (d is null || string.IsNullOrWhiteSpace(d.Id))
            {
                continue;
            }

            var tid = CanonicalizeOldDetail(d);
            if (tid.Length == 0)
            {
                continue;
            }

            oldDetailByCanonical.TryAdd(tid, d);

            var refs = new[]
            {
                d.Id,
                d.Path,
                d.TargetPath,
                d.Aumid,
                CatalogIdentity.TryGetTargetPath(d),
                CatalogIdentity.TryGetAumid(d)
            };
            foreach (var reference in refs)
            {
                foreach (var k in index.GetReferenceKeys(reference))
                {
                    tombByRefKey.TryAdd(k, tid);
                }
            }
        }

        // 每个规范 id 的最佳详情来源：候选新扫描（fresh）> 旧墓碑详情 > 占位。
        var preferFresh = new Dictionary<string, ScannedAppDto>(StringComparer.OrdinalIgnoreCase);
        var fallbackOld = new Dictionary<string, ScannedAppDto>(StringComparer.OrdinalIgnoreCase);
        var fallbackSource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void Register(string reference)
        {
            if (string.IsNullOrWhiteSpace(reference))
            {
                return;
            }

            var refTrim = reference.Trim();
            var resolved = index.Resolve(refTrim);
            ScannedAppDto? fresh = null;
            string canonicalId;

            if (resolved is not null)
            {
                fresh = index.FindApp(resolved);
                canonicalId = fresh?.Id ?? resolved;
            }
            else
            {
                // 解析不到候选：看看是否属于某个旧墓碑（旧 lnk 路径 / 旧 id 别名）。
                string? tombId = null;
                foreach (var k in index.GetReferenceKeys(refTrim))
                {
                    if (tombByRefKey.TryGetValue(k, out tombId))
                    {
                        break;
                    }
                }

                canonicalId = !string.IsNullOrEmpty(tombId) ? tombId! : CatalogIdentity.CanonicalizeReference(refTrim);
            }

            if (canonicalId.Length == 0)
            {
                return;
            }

            if (removedSet.Add(canonicalId))
            {
                removed.Add(canonicalId);
            }

            if (fresh is not null && !preferFresh.ContainsKey(canonicalId))
            {
                preferFresh[canonicalId] = fresh;
            }

            if (!fallbackOld.ContainsKey(canonicalId) &&
                oldDetailByCanonical.TryGetValue(canonicalId, out var old))
            {
                fallbackOld[canonicalId] = old;
            }

            if (!fallbackSource.ContainsKey(canonicalId))
            {
                fallbackSource[canonicalId] = refTrim;
            }
        }

        // 先按旧 Removed 顺序迁移黑名单 id。
        foreach (var r in prior.Removed)
        {
            Register(r);
        }

        // 再把旧 RemovedApps 中的墓碑（即使旧 Removed 漏了/写的是别名）补进黑名单，保证继续生效。
        foreach (var d in prior.RemovedApps)
        {
            if (d is null || string.IsNullOrWhiteSpace(d.Id))
            {
                continue;
            }

            var tid = CanonicalizeOldDetail(d);
            if (tid.Length == 0)
            {
                continue;
            }

            if (removedSet.Add(tid))
            {
                removed.Add(tid);
            }

            var fresh = index.FindApp(tid);
            if (fresh is not null && !preferFresh.ContainsKey(tid))
            {
                preferFresh[tid] = fresh;
            }

            if (!fallbackOld.ContainsKey(tid))
            {
                fallbackOld[tid] = d;
            }

            if (!fallbackSource.ContainsKey(tid))
            {
                fallbackSource[tid] = d.Id.Trim();
            }
        }

        var removedApps = new List<ScannedAppDto>(removed.Count);
        foreach (var id in removed)
        {
            if (preferFresh.TryGetValue(id, out var fresh))
            {
                removedApps.Add(CatalogIdentity.Clone(fresh));
                continue;
            }

            if (fallbackOld.TryGetValue(id, out var old))
            {
                var copy = CatalogIdentity.Clone(old);
                copy.Id = id;
                var source = fallbackSource.GetValueOrDefault(id) ?? old.Id;
                if (string.IsNullOrWhiteSpace(copy.Name) ||
                    string.Equals(copy.Name, copy.Id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(copy.Name, source, StringComparison.OrdinalIgnoreCase))
                {
                    copy.Name = CatalogIdentity.FriendlyNameFromId(source);
                }

                if (string.IsNullOrWhiteSpace(copy.TargetPath) &&
                    !CatalogIdentity.IsAumid(id) &&
                    CatalogIdentity.IsPathLike(id))
                {
                    copy.TargetPath = id;
                }

                removedApps.Add(copy);
                continue;
            }

            removedApps.Add(CreatePlaceholder(id, fallbackSource.GetValueOrDefault(id) ?? id));
        }

        return new RemovedState { Removed = removed, RemovedApps = removedApps };
    }

    private static ScannedAppDto CreatePlaceholder(string id, string friendlySource)
    {
        var isAumid = CatalogIdentity.IsAumid(id);
        var nameSource = !string.IsNullOrWhiteSpace(friendlySource) && CatalogIdentity.IsPathLike(friendlySource)
            ? friendlySource
            : id;
        return new ScannedAppDto
        {
            Id = id,
            Name = CatalogIdentity.FriendlyNameFromId(nameSource),
            Path = !isAumid && CatalogIdentity.IsPathLike(id) ? id : null,
            TargetPath = !isAumid && CatalogIdentity.IsPathLike(id) ? id : null,
            Aumid = isAumid ? id : null,
            Kind = isAumid ? AppEntryKind.Packaged.ToString() : AppEntryKind.Win32.ToString(),
            Source = null,
            Manual = false,
            Valid = false
        };
    }

    #endregion

    #region 扫描来源 1：快捷方式

    private IEnumerable<ScannedAppDto> ScanShortcuts()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

        var dirs = new List<(string Path, bool IsDesktop)>();
        void AddDir(string? dir, bool isDesktop)
        {
            if (!string.IsNullOrWhiteSpace(dir))
            {
                dirs.Add((dir!, isDesktop));
            }
        }

        // 公共桌面也属于「桌面」优先级（旧实现误标成开始菜单）。
        AddDir(desktop, true);
        AddDir(commonDesktop, true);
        AddDir(Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs"), false);
        AddDir(Path.Combine(programData, @"Microsoft\Windows\Start Menu\Programs"), false);

        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<ScannedAppDto>();

        foreach (var (dir, isDesktop) in dirs)
        {
            if (!seenDirs.Add(dir) || !Directory.Exists(dir))
            {
                continue;
            }

            var source = isDesktop ? SourceDesktop : SourceStartMenu;
            foreach (var lnk in SafeEnumerateFiles(dir, "*.lnk"))
            {
                var app = BuildShortcutCandidate(lnk, source);
                if (app is not null)
                {
                    results.Add(app);
                }
            }
        }

        return results;
    }

    private static ScannedAppDto? BuildShortcutCandidate(string lnk, string source)
    {
        ShortcutInfo? info;
        try
        {
            info = ShellLinkFactory.Resolve(lnk);
        }
        catch
        {
            return null;
        }

        if (info?.TargetPath is null)
        {
            return null;
        }

        var rawTarget = info.TargetPath.Trim().Trim('"').Trim();
        if (rawTarget.Length == 0)
        {
            return null;
        }

        // 过滤：卸载程序、帮助文档、网址、失效目标
        if (IsFiltered(lnk, info))
        {
            return null;
        }

        // AUMID 目标快捷方式（例如 ChatGPT.lnk → OpenAI.Codex_...!App）：作为商店应用候选，
        // 以「桌面/开始菜单」优先级参与去重，从而能从旧 lnk 路径引用映射回 AUMID。
        if (CatalogIdentity.IsAumid(rawTarget))
        {
            var (iconKey, iconStamp) = BuildAumidShortcutIcon(lnk, info.IconLocation);
            return new ScannedAppDto
            {
                Id = rawTarget,
                Aumid = rawTarget,
                Name = Path.GetFileNameWithoutExtension(lnk),
                Path = lnk,
                Kind = AppEntryKind.Packaged.ToString(),
                Source = source,
                IconKey = iconKey,
                IconStamp = iconStamp,
                TargetPath = null,
                TargetStamp = 0,
                ShortcutStamp = CatalogIdentity.GetFileStamp(lnk),
                Valid = true
            };
        }

        var isExe = string.Equals(Path.GetExtension(rawTarget), ".exe", StringComparison.OrdinalIgnoreCase);
        if (!isExe)
        {
            return null;
        }

        // 规范化真实目标（解析符号链接/8.3 名/真实大小写）；必须存在。
        var targetPath = CatalogIdentity.ResolveTargetPath(rawTarget);
        if (string.IsNullOrEmpty(targetPath) || !CatalogIdentity.FileExistsSafe(targetPath))
        {
            return null;
        }

        var (iconKeyForTarget, iconStampForTarget) = CatalogIdentity.BuildIconToken(targetPath, info.IconLocation);

        return new ScannedAppDto
        {
            Id = targetPath.ToLowerInvariant(),
            Name = Path.GetFileNameWithoutExtension(lnk),
            Path = lnk, // 用 .lnk 启动以保留参数与兼容性
            Arguments = string.IsNullOrEmpty(info.Arguments) ? null : info.Arguments,
            WorkingDirectory = string.IsNullOrEmpty(info.WorkingDirectory) ? null : info.WorkingDirectory,
            IconKey = iconKeyForTarget,
            TargetPath = targetPath,
            TargetStamp = CatalogIdentity.GetFileStamp(targetPath),
            ShortcutStamp = CatalogIdentity.GetFileStamp(lnk),
            IconStamp = iconStampForTarget,
            Kind = AppEntryKind.Win32.ToString(),
            Source = source,
            Valid = true
        };
    }

    /// <summary>
    /// AUMID 快捷方式没有本地目标 exe：优先用快捷方式自定义图标文件；否则用 .lnk 自身作为图标来源
    /// （IconService 能对 .lnk 做 Shell 取图标），避免把 AUMID 当路径拼出假路径。
    /// </summary>
    private static (string IconKey, long IconStamp) BuildAumidShortcutIcon(string lnk, string? iconLocation)
    {
        var raw = iconLocation?.Trim().Trim('"') ?? string.Empty;
        if (raw.Length > 0 && raw[0] != ',')
        {
            try
            {
                var spec = IconSourceSpec.FromShortcut(null, iconLocation);
                if (!string.IsNullOrEmpty(spec.Path) && CatalogIdentity.FileExistsSafe(spec.Path))
                {
                    return (spec.ToToken(), CatalogIdentity.GetFileStamp(spec.Path));
                }
            }
            catch
            {
                // 回退到 .lnk 自身
            }
        }

        var lnkSpec = new IconSourceSpec(lnk, 0);
        return (lnkSpec.ToToken(), CatalogIdentity.GetFileStamp(lnk));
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
                    string? publisher = null;
                    try
                    {
                        publisher = package.PublisherDisplayName;
                    }
                    catch
                    {
                        // 发布者读取失败不影响条目
                    }

                    var apps = package.GetAppListEntries();
                    var version = package.Id.Version;
                    var versionText = $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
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
                            Publisher = string.IsNullOrWhiteSpace(publisher) ? null : publisher,
                            Kind = AppEntryKind.Packaged.ToString(),
                            Source = SourcePackageManager,
                            // 商店/系统应用没有本地 exe 或快捷方式：用 AUMID + 包版本做图标来源，
                            // IconService 通过 PackageManager → AppListEntry.DisplayInfo.GetLogo 取包图标。
                            IconKey = IconSourceSpec.CreatePackagedToken(aumid, versionText),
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

    #region 手动添加项

    /// <summary>
    /// 从旧 DTO / 新输入重建手动项：重新解析目标/图标/时间戳（手动目标缺失时保留条目但 Valid=false、
    /// targetStamp=0，避免 CachePolicy 因“缺失文件+旧 stamp”反复判过期）。
    /// </summary>
    private static ScannedAppDto? BuildManualCandidate(ScannedAppDto old)
    {
        if (old is null)
        {
            return null;
        }

        var launchPath = !string.IsNullOrWhiteSpace(old.Path) ? old.Path!.Trim() : old.TargetPath?.Trim();
        var targetHint = !string.IsNullOrWhiteSpace(old.TargetPath) ? old.TargetPath!.Trim() : null;
        var isLnk = !string.IsNullOrWhiteSpace(launchPath) &&
                    launchPath!.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

        ShortcutInfo? info = null;
        if (isLnk && CatalogIdentity.FileExistsSafe(launchPath))
        {
            try
            {
                info = ShellLinkFactory.Resolve(launchPath!);
            }
            catch
            {
                info = null;
            }
        }

        var shortcutTarget = info?.TargetPath?.Trim().Trim('"').Trim();
        if (isLnk && !string.IsNullOrEmpty(shortcutTarget) && CatalogIdentity.IsAumid(shortcutTarget))
        {
            var (aumidIconKey, aumidIconStamp) = BuildAumidShortcutIcon(launchPath!, info!.IconLocation);
            return new ScannedAppDto
            {
                Id = shortcutTarget,
                Aumid = shortcutTarget,
                Name = PickManualName(old.Name, old.Id, launchPath, null),
                Path = launchPath,
                Arguments = old.Arguments ?? (string.IsNullOrEmpty(info.Arguments) ? null : info.Arguments),
                WorkingDirectory = old.WorkingDirectory ?? (string.IsNullOrEmpty(info.WorkingDirectory) ? null : info.WorkingDirectory),
                Kind = AppEntryKind.Packaged.ToString(),
                Source = SourceManual,
                Manual = true,
                Valid = true,
                IconKey = aumidIconKey,
                IconStamp = aumidIconStamp,
                ShortcutStamp = CatalogIdentity.GetFileStamp(launchPath),
                TargetPath = null,
                TargetStamp = 0,
                Publisher = old.Publisher
            };
        }

        string rawTarget;
        if (!string.IsNullOrEmpty(shortcutTarget))
        {
            rawTarget = shortcutTarget;
        }
        else if (targetHint is not null)
        {
            rawTarget = targetHint;
        }
        else if (!string.IsNullOrWhiteSpace(launchPath))
        {
            rawTarget = launchPath!;
        }
        else
        {
            rawTarget = old.Id?.Trim() ?? string.Empty;
        }

        if (rawTarget.Length == 0)
        {
            return null;
        }

        var targetPath = CatalogIdentity.ResolveTargetPath(rawTarget);
        if (string.IsNullOrEmpty(targetPath))
        {
            // 手动项目标异常（例如 AUMID 无 Aumid 字段）：保留原值
            targetPath = rawTarget;
        }

        var targetExists = CatalogIdentity.FileExistsSafe(targetPath);
        var (iconKey, iconStamp) = BuildManualIcon(targetPath, targetExists, info, old);
        var name = PickManualName(old.Name, old.Id, launchPath, targetPath);

        return new ScannedAppDto
        {
            Id = targetPath.ToLowerInvariant(),
            Name = name,
            Path = !string.IsNullOrWhiteSpace(launchPath) ? launchPath : targetPath,
            Aumid = null,
            Kind = string.Equals(old.Kind, nameof(AppEntryKind.Packaged), StringComparison.OrdinalIgnoreCase)
                ? AppEntryKind.Win32.ToString()
                : (string.IsNullOrWhiteSpace(old.Kind) ? AppEntryKind.Win32.ToString() : old.Kind),
            Arguments = old.Arguments ?? (string.IsNullOrEmpty(info?.Arguments) ? null : info!.Arguments),
            WorkingDirectory = old.WorkingDirectory ?? (string.IsNullOrEmpty(info?.WorkingDirectory) ? null : info!.WorkingDirectory),
            IconKey = iconKey,
            TargetPath = targetPath,
            TargetStamp = targetExists ? CatalogIdentity.GetFileStamp(targetPath) : 0,
            ShortcutStamp = isLnk ? CatalogIdentity.GetFileStamp(launchPath) : 0,
            IconStamp = iconStamp,
            Publisher = old.Publisher,
            Source = SourceManual,
            Manual = true,
            Valid = targetExists
        };
    }

    private static (string IconKey, long IconStamp) BuildManualIcon(
        string targetPath,
        bool targetExists,
        ShortcutInfo? info,
        ScannedAppDto old)
    {
        // 手动项本身是快捷方式：按快捷方式图标位置解析（和扫描快捷方式一致）。
        if (info is not null)
        {
            var (key, stamp) = CatalogIdentity.BuildIconToken(targetPath, info.IconLocation);
            if (!string.IsNullOrEmpty(key))
            {
                return (key, stamp);
            }
        }

        // 保留旧手动项里显式设置/已存在的自定义图标令牌（迁移旧手动项时尤其重要）。
        if (!string.IsNullOrWhiteSpace(old.IconKey))
        {
            try
            {
                var parsed = IconSourceSpec.Parse(old.IconKey, targetPath);
                if (!string.IsNullOrEmpty(parsed.Path) &&
                    (string.Equals(parsed.Path, targetPath, StringComparison.OrdinalIgnoreCase) ||
                     CatalogIdentity.FileExistsSafe(parsed.Path)))
                {
                    var spec = new IconSourceSpec(parsed.Path, parsed.Index);
                    return (spec.ToToken(), CatalogIdentity.GetFileStamp(spec.Path));
                }
            }
            catch
            {
                // 旧令牌损坏：退回目标自身
            }
        }

        var fallback = new IconSourceSpec(targetPath, 0);
        return (fallback.ToToken(), targetExists ? CatalogIdentity.GetFileStamp(targetPath) : 0);
    }

    /// <summary>手动项显示名：保留正常名字；旧数据里直接存了整条路径/原始 id 的，回退到文件名（无扩展名）。</summary>
    private static string PickManualName(string? oldName, string? oldId, string? launchPath, string? targetPath)
    {
        if (!string.IsNullOrWhiteSpace(oldName))
        {
            var name = oldName.Trim();
            var isRawPath = name.Contains('\\') || name.Contains('/');
            if (!isRawPath &&
                !string.Equals(name, oldId?.Trim(), StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(name, launchPath?.Trim(), StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(name, targetPath?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        var source = !string.IsNullOrWhiteSpace(launchPath) ? launchPath : targetPath;
        if (!string.IsNullOrWhiteSpace(source))
        {
            try
            {
                var fileName = Path.GetFileNameWithoutExtension(source);
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    return fileName;
                }
            }
            catch
            {
                // 忽略非法路径
            }
        }

        return "未知应用";
    }

    #endregion
}
