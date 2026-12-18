using Mountain.Data;

namespace Mountain.Services;

/// <summary>
/// 旧引用（exe id / .lnk 路径 / 旧目录 id / AUMID）→ 当前目录规范 id 的索引。
/// 同时吃进本次扫描的「全部候选」（去重前，含落选快捷方式与 AUMID 目标快捷方式）
/// 与上一份目录快照，从而把旧版 lnk 路径时代的 store 引用重新映射到规范目标。
/// </summary>
public sealed class CatalogReferenceIndex
{
    private readonly Dictionary<string, string> _exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _lnkByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _exeByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ScannedAppDto> _apps = new(StringComparer.OrdinalIgnoreCase);

    private CatalogReferenceIndex()
    {
    }

    public static CatalogReferenceIndex Build(
        IReadOnlyList<ScannedAppDto> allCandidates,
        IReadOnlyList<ScannedAppDto> allWinners,
        CatalogFile? priorCatalog)
    {
        var index = new CatalogReferenceIndex();
        var winnerByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var winner in allWinners)
        {
            if (winner is null || string.IsNullOrWhiteSpace(winner.Id))
            {
                continue;
            }

            try
            {
                winnerByKey[CatalogIdentity.DedupeKey(winner)] = winner.Id;
            }
            catch
            {
                // 单个坏条目不阻断整体映射
            }

            index._apps[winner.Id] = winner;
        }

        string WinnerIdFor(ScannedAppDto candidate)
        {
            if (candidate is null || string.IsNullOrWhiteSpace(candidate.Id))
            {
                return string.Empty;
            }

            try
            {
                var key = CatalogIdentity.DedupeKey(candidate);
                if (winnerByKey.TryGetValue(key, out var winnerId))
                {
                    return winnerId;
                }
            }
            catch
            {
                // 忽略
            }

            return candidate.Id;
        }

        // 1) 本次扫描的全部候选（含落选者、AUMID 快捷方式、手动项）。
        var lnkNameOwners = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var exeNameOwners = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in allCandidates)
        {
            if (candidate is null)
            {
                continue;
            }

            var winnerId = WinnerIdFor(candidate);
            if (string.IsNullOrEmpty(winnerId))
            {
                continue;
            }

            index.AddAppKeys(candidate, winnerId, lnkNameOwners, exeNameOwners, winnerId);
        }

        // 2) 名称兜底只在唯一时生效（例如桌面被重定向导致旧 .lnk 完整路径不匹配）。
        index.FinalizeNameMap(index._lnkByName, lnkNameOwners);
        index.FinalizeNameMap(index._exeByName, exeNameOwners);

        // 3) 上一份目录快照：旧 id / 旧 lnk path / 旧 iconKey / AUMID 都映射到当前规范 id。
        if (priorCatalog is not null)
        {
            foreach (var old in priorCatalog.Apps)
            {
                index.AddPriorApp(old, lnkNameOwners, exeNameOwners);
            }

            foreach (var old in priorCatalog.RemovedApps)
            {
                index.AddPriorApp(old, lnkNameOwners, exeNameOwners);
            }
        }

        return index;
    }

    /// <summary>只构建“当前候选 + 旧快照”的轻量索引（用于不需要名称兜底的场景时也走同一实现）。</summary>
    public static CatalogReferenceIndex Build(IReadOnlyList<ScannedAppDto> allCandidates, IReadOnlyList<ScannedAppDto> allWinners)
        => Build(allCandidates, allWinners, null);

    private void AddPriorApp(ScannedAppDto old, Dictionary<string, HashSet<string>> lnkNameOwners, Dictionary<string, HashSet<string>> exeNameOwners)
    {
        if (old is null || string.IsNullOrWhiteSpace(old.Id))
        {
            return;
        }

        var mapped = Resolve(old.Id)
                     ?? Resolve(old.TargetPath)
                     ?? Resolve(old.Path)
                     ?? Resolve(old.Aumid)
                     ?? Resolve(ExtractTargetFromIconKey(old.IconKey));

        if (mapped is null)
        {
            try
            {
                mapped = CatalogIdentity.DedupeKey(old) is var key && _exact.TryGetValue("dedupe:" + key, out var byKey)
                    ? byKey
                    : null;
            }
            catch
            {
                mapped = null;
            }
        }

        // 确保 prior 的 dedupe key 也能映射到候选 winner（Build 时未把 key 写入 _exact）。
        if (mapped is null)
        {
            mapped = ResolvePriorByTarget(old);
        }

        if (mapped is null)
        {
            var fallback = CatalogIdentity.TryGetAumid(old) ?? CatalogIdentity.TryGetTargetPath(old) ?? old.Id;
            mapped = CatalogIdentity.CanonicalizeReference(fallback);
        }

        if (string.IsNullOrEmpty(mapped))
        {
            mapped = old.Id;
        }

        AddAppKeys(old, old.Id, lnkNameOwners, exeNameOwners, mapped);
    }

    private string? ResolvePriorByTarget(ScannedAppDto old)
    {
        var target = CatalogIdentity.TryGetTargetPath(old);
        if (!string.IsNullOrEmpty(target))
        {
            var key = CatalogIdentity.CanonicalTargetKey(target);
            if (!string.IsNullOrEmpty(key) && _exact.TryGetValue("target:" + key, out var id))
            {
                return id;
            }
        }

        var aumid = CatalogIdentity.TryGetAumid(old);
        if (!string.IsNullOrEmpty(aumid) && _exact.TryGetValue("aumid:" + aumid.ToLowerInvariant(), out var aid))
        {
            return aid;
        }

        return null;
    }

    private static string? ExtractTargetFromIconKey(string? iconKey)
    {
        if (string.IsNullOrWhiteSpace(iconKey))
        {
            return null;
        }

        try
        {
            var spec = IconSourceSpec.Parse(iconKey);
            return string.IsNullOrEmpty(spec.Path) || CatalogIdentity.IsAumid(spec.Path) ? null : spec.Path;
        }
        catch
        {
            return null;
        }
    }

    private void AddAppKeys(
        ScannedAppDto app,
        string rawId,
        Dictionary<string, HashSet<string>> lnkNameOwners,
        Dictionary<string, HashSet<string>> exeNameOwners,
        string mappedId)
    {
        if (string.IsNullOrEmpty(mappedId))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(rawId))
        {
            AddExact("id:" + rawId.Trim().ToLowerInvariant(), mappedId);
        }

        if (!string.IsNullOrWhiteSpace(app.Id))
        {
            AddExact("id:" + app.Id.Trim().ToLowerInvariant(), mappedId);
        }

        var aumid = CatalogIdentity.TryGetAumid(app);
        if (!string.IsNullOrEmpty(aumid))
        {
            AddExact("aumid:" + aumid.ToLowerInvariant(), mappedId);
        }

        var targetPath = CatalogIdentity.TryGetTargetPath(app);
        AddTargetKey(targetPath, mappedId);
        AddTargetKey(ExtractTargetFromIconKey(app.IconKey), mappedId);

        if (!string.IsNullOrWhiteSpace(app.Path))
        {
            AddPathKey(app.Path, mappedId);
            if (app.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                AddNameOwner(lnkNameOwners, app.Path, mappedId);
            }
            else if (app.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                AddNameOwner(exeNameOwners, app.Path, mappedId);
            }
        }

        if (!string.IsNullOrEmpty(targetPath) && targetPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            AddNameOwner(exeNameOwners, targetPath, mappedId);
        }

        if (!string.IsNullOrWhiteSpace(app.Aumid))
        {
            AddExact("aumid:" + app.Aumid.Trim().ToLowerInvariant(), mappedId);
        }
    }

    private void AddTargetKey(string? target, string mappedId)
    {
        if (string.IsNullOrWhiteSpace(target) || CatalogIdentity.IsAumid(target))
        {
            return;
        }

        var key = CatalogIdentity.CanonicalTargetKey(target);
        if (!string.IsNullOrEmpty(key))
        {
            AddExact("target:" + key, mappedId);
        }
    }

    private void AddPathKey(string? path, string mappedId)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var norm = CatalogIdentity.NormalizeLookupPath(path);
        if (!string.IsNullOrEmpty(norm))
        {
            AddExact("path:" + norm.ToLowerInvariant(), mappedId);
        }

        AddExact("path:" + path.Trim().ToLowerInvariant(), mappedId);
    }

    private void AddExact(string key, string value)
    {
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(value))
        {
            return;
        }

        // 扫描候选先写入：已有映射不被后来者覆盖。
        _exact.TryAdd(key, value);
    }

    private static void AddNameOwner(Dictionary<string, HashSet<string>> owners, string path, string mappedId)
    {
        var name = SafeFileName(path);
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        if (!owners.TryGetValue(name, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            owners[name] = set;
        }

        set.Add(mappedId);
    }

    private void FinalizeNameMap(Dictionary<string, string> map, Dictionary<string, HashSet<string>> owners)
    {
        foreach (var (name, ids) in owners)
        {
            if (ids.Count == 1)
            {
                map[name] = ids.First();
            }
        }
    }

    private static string SafeFileName(string path)
    {
        try
        {
            return Path.GetFileName(path.Trim().Trim('"'));
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>解析旧引用为当前规范应用 id；无法解析时返回 null。</summary>
    public string? Resolve(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        var raw = reference.Trim().Trim('"').Trim();
        if (raw.Length == 0)
        {
            return null;
        }

        try
        {
            return ResolveCore(raw);
        }
        catch
        {
            return null;
        }
    }

    private string? ResolveCore(string raw)
    {
        var lower = raw.ToLowerInvariant();

        if (_exact.TryGetValue("id:" + lower, out var id))
        {
            return id;
        }

        if (_exact.TryGetValue("aumid:" + lower, out id))
        {
            return id;
        }

        if (CatalogIdentity.IsAumid(raw))
        {
            return null;
        }

        var norm = CatalogIdentity.NormalizeLookupPath(raw);
        if (!string.IsNullOrEmpty(norm) && _exact.TryGetValue("path:" + norm.ToLowerInvariant(), out id))
        {
            return id;
        }

        var targetKey = CatalogIdentity.CanonicalTargetKey(raw);
        if (!string.IsNullOrEmpty(targetKey) && _exact.TryGetValue("target:" + targetKey, out id))
        {
            return id;
        }

        if (_exact.TryGetValue("path:" + lower, out id))
        {
            return id;
        }

        if (_exact.TryGetValue("target:" + lower, out id))
        {
            return id;
        }

        if (raw.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var name = SafeFileName(raw);
            if (!string.IsNullOrEmpty(name) && _lnkByName.TryGetValue(name, out id))
            {
                return id;
            }
        }
        else if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var name = SafeFileName(raw);
            if (!string.IsNullOrEmpty(name) && _exeByName.TryGetValue(name, out id))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>当前（去重后）应用详情；找不到返回 null。</summary>
    public ScannedAppDto? FindApp(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return _apps.TryGetValue(id.Trim(), out var app) ? app : null;
    }

    /// <summary>把引用归一到用于“是否同一应用”比较的键（解析成功用规范 id，否则用规范路径）。</summary>
    public string IdentityKey(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return string.Empty;
        }

        var resolved = Resolve(reference);
        if (!string.IsNullOrEmpty(resolved))
        {
            return "resolved:" + resolved.ToLowerInvariant();
        }

        return "raw:" + CatalogIdentity.CanonicalizeReference(reference);
    }

    public bool SameApp(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
        {
            return false;
        }

        if (string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var ka = IdentityKey(a);
        var kb = IdentityKey(b);
        return ka.Length > 0 && string.Equals(ka, kb, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 一个引用可能对应的所有查表键（用于把旧 RemovedApps 详情与旧黑名单别名对齐）。
    /// </summary>
    public IEnumerable<string> GetReferenceKeys(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            yield break;
        }

        var raw = reference.Trim();
        yield return "raw:" + raw.ToLowerInvariant();

        if (CatalogIdentity.IsAumid(raw))
        {
            yield return "aumid:" + raw.ToLowerInvariant();
            yield break;
        }

        var norm = CatalogIdentity.NormalizeLookupPath(raw);
        if (!string.IsNullOrEmpty(norm))
        {
            yield return "path:" + norm.ToLowerInvariant();
        }

        yield return "path:" + raw.ToLowerInvariant();

        var targetKey = CatalogIdentity.CanonicalTargetKey(raw);
        if (!string.IsNullOrEmpty(targetKey))
        {
            yield return "target:" + targetKey;
        }

        yield return "target:" + raw.ToLowerInvariant();

        if (raw.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var name = SafeFileName(raw);
            if (!string.IsNullOrEmpty(name))
            {
                yield return "lnkname:" + name;
            }
        }
        else if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var name = SafeFileName(raw);
            if (!string.IsNullOrEmpty(name))
            {
                yield return "exename:" + name;
            }
        }
    }
}

/// <summary>
/// 把 store.json 里旧版 lnk 路径时代的引用迁移为当前目录 id：
/// Dock（按规范应用去重并补全 path/aumid）、Groups（保留无法解析的条目）、Aliases、AppOrder。
/// 不修改任何无法解析的引用；仅在确实变化时返回 true（由调用方保存）。
/// </summary>
public static class CatalogReferenceMigrator
{
    public static bool Migrate(StoreFile store, CatalogReferenceIndex index)
    {
        if (store is null || index is null)
        {
            return false;
        }

        var changed = false;
        changed |= MigrateDock(store, index);
        changed |= MigrateGroups(store, index);
        changed |= MigrateAliases(store, index);
        changed |= MigrateAppOrder(store, index);
        return changed;
    }

    private static bool MigrateDock(StoreFile store, CatalogReferenceIndex index)
    {
        if (store.Dock is null)
        {
            return false;
        }

        var changed = false;
        var result = new List<DockItemDto>(store.Dock.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in store.Dock)
        {
            if (item is null)
            {
                changed = true;
                continue;
            }

            var resolvedId = ResolveDockItem(item, index);
            if (resolvedId is not null)
            {
                var app = index.FindApp(resolvedId);
                var appId = app?.Id ?? resolvedId;
                if (!seen.Add("id:" + appId))
                {
                    // 同一应用被固定了多次（旧 lnk id + exe id / 多条快捷方式）：保留第一条。
                    changed = true;
                    continue;
                }

                var newItem = new DockItemDto
                {
                    Id = appId,
                    Path = app is not null && !string.IsNullOrEmpty(app.Path) ? app.Path : item.Path,
                    Title = string.IsNullOrWhiteSpace(item.Title) ? (app?.Name ?? string.Empty) : item.Title,
                    Aumid = app is not null ? app.Aumid : item.Aumid
                };

                if (!SameDock(item, newItem))
                {
                    changed = true;
                }

                result.Add(newItem);
            }
            else
            {
                var rawKey = "raw:" + (item.Id ?? string.Empty).Trim().ToLowerInvariant() +
                             "|" + (item.Path ?? string.Empty).Trim().ToLowerInvariant();
                if (!seen.Add(rawKey))
                {
                    changed = true;
                    continue;
                }

                result.Add(item);
            }
        }

        if (result.Count != store.Dock.Count)
        {
            changed = true;
        }

        if (changed)
        {
            store.Dock = result;
        }

        return changed;
    }

    private static string? ResolveDockItem(DockItemDto item, CatalogReferenceIndex index)
    {
        if (!string.IsNullOrWhiteSpace(item.Id))
        {
            var byId = index.Resolve(item.Id);
            if (byId is not null)
            {
                return byId;
            }
        }

        if (!string.IsNullOrWhiteSpace(item.Aumid))
        {
            var byAumid = index.Resolve(item.Aumid);
            if (byAumid is not null)
            {
                return byAumid;
            }
        }

        if (!string.IsNullOrWhiteSpace(item.Path))
        {
            var byPath = index.Resolve(item.Path);
            if (byPath is not null)
            {
                return byPath;
            }
        }

        return null;
    }

    private static bool SameDock(DockItemDto a, DockItemDto b) =>
        string.Equals(a.Id, b.Id, StringComparison.Ordinal) &&
        string.Equals(a.Path, b.Path, StringComparison.Ordinal) &&
        string.Equals(a.Title, b.Title, StringComparison.Ordinal) &&
        string.Equals(a.Aumid, b.Aumid, StringComparison.Ordinal);

    private static bool MigrateGroups(StoreFile store, CatalogReferenceIndex index)
    {
        if (store.Groups is null)
        {
            return false;
        }

        var changed = false;
        foreach (var group in store.Groups)
        {
            if (group?.Paths is null)
            {
                continue;
            }

            var result = new List<string>(group.Paths.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in group.Paths)
            {
                if (raw is null)
                {
                    changed = true;
                    continue;
                }

                var resolved = index.Resolve(raw);
                string value;
                string key;
                if (resolved is not null)
                {
                    var app = index.FindApp(resolved);
                    value = app?.Id ?? resolved;
                    key = "id:" + value;
                }
                else
                {
                    // 无法解析（未安装/无快捷方式）：原样保留，等重装后还能匹配。
                    value = raw;
                    key = "raw:" + raw.Trim().ToLowerInvariant();
                }

                if (!seen.Add(key))
                {
                    changed = true;
                    continue;
                }

                if (!string.Equals(value, raw, StringComparison.Ordinal))
                {
                    changed = true;
                }

                result.Add(value);
            }

            if (result.Count != group.Paths.Count)
            {
                changed = true;
            }

            if (!result.SequenceEqual(group.Paths, StringComparer.Ordinal))
            {
                changed = true;
                group.Paths = result;
            }
        }

        return changed;
    }

    private static bool MigrateAliases(StoreFile store, CatalogReferenceIndex index)
    {
        if (store.Aliases is null)
        {
            return false;
        }

        var changed = false;
        var result = new Dictionary<string, string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in store.Aliases)
        {
            var rawKey = kv.Key ?? string.Empty;
            var resolved = index.Resolve(rawKey);
            string newKey;
            if (resolved is not null)
            {
                var app = index.FindApp(resolved);
                // store 别名键统一为小写 id（AUMID 也小写），与 SetAlias 的写入约定一致。
                newKey = (app?.Id ?? resolved).ToLowerInvariant();
            }
            else
            {
                newKey = rawKey;
            }

            if (!seen.Add(newKey.ToLowerInvariant()))
            {
                changed = true;
                continue;
            }

            if (!string.Equals(newKey, rawKey, StringComparison.Ordinal))
            {
                changed = true;
            }

            result[newKey] = kv.Value;
        }

        if (result.Count != store.Aliases.Count)
        {
            changed = true;
        }

        if (changed)
        {
            store.Aliases = result;
        }

        return changed;
    }

    private static bool MigrateAppOrder(StoreFile store, CatalogReferenceIndex index)
    {
        if (store.AppOrder is null)
        {
            return false;
        }

        var changed = false;
        var result = new List<string>(store.AppOrder.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in store.AppOrder)
        {
            if (raw is null)
            {
                changed = true;
                continue;
            }

            var resolved = index.Resolve(raw);
            string value;
            string key;
            if (resolved is not null)
            {
                var app = index.FindApp(resolved);
                value = app?.Id ?? resolved;
                key = "id:" + value;
            }
            else
            {
                value = raw;
                key = "raw:" + raw.Trim().ToLowerInvariant();
            }

            if (!seen.Add(key))
            {
                changed = true;
                continue;
            }

            if (!string.Equals(value, raw, StringComparison.Ordinal))
            {
                changed = true;
            }

            result.Add(value);
        }

        if (result.Count != store.AppOrder.Count)
        {
            changed = true;
        }

        if (!result.SequenceEqual(store.AppOrder, StringComparer.Ordinal))
        {
            changed = true;
            store.AppOrder = result;
        }

        return changed;
    }
}
