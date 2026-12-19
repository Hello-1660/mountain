namespace Mountain.Services;

/// <summary>
/// 图标来源规格。持久化在 <c>ScannedAppDto.IconKey</c> 中，格式为 <c>path,index</c>
/// （无 index 的旧数据按 0 解析，例如 18 位旧缓存里的纯 exe 路径）。
/// 这样缓存键可以同时覆盖「图标文件路径 + 图标索引 + 文件修改时间」，
/// 避免 exe/ico 更新或快捷方式换图标后仍命中旧 PNG。
/// </summary>
public readonly record struct IconSourceSpec(string Path, int Index)
{
    /// <summary>
    /// 商店/打包应用（没有本地 exe / 快捷方式）的图标来源令牌前缀：
    /// <c>aumid:{AppUserModelId}|v={PackageVersion}</c>。
    /// 版本参与令牌与缓存键，包更新后旧 PNG 自然失效。
    /// </summary>
    public const string PackagedPrefix = "aumid:";

    private const string PackageVersionSeparator = "|v=";

    /// <summary>构造打包应用的图标来源令牌（AUMID 不含 '|'，分隔安全）。</summary>
    public static string CreatePackagedToken(string aumid, string version) =>
        $"{PackagedPrefix}{aumid.Trim()}{PackageVersionSeparator}{version}";

    /// <summary>解析打包应用图标令牌；非打包令牌或格式不合法时返回 false。</summary>
    public static bool TryParsePackagedToken(string? token, out string aumid, out string version)
    {
        aumid = string.Empty;
        version = string.Empty;
        var raw = token?.Trim() ?? string.Empty;
        if (!raw.StartsWith(PackagedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = raw[PackagedPrefix.Length..];
        var sep = rest.LastIndexOf(PackageVersionSeparator, StringComparison.Ordinal);
        if (sep <= 0)
        {
            return false;
        }

        var id = rest[..sep].Trim();
        if (id.Length == 0 || !id.Contains('!'))
        {
            return false;
        }

        aumid = id;
        version = rest[(sep + PackageVersionSeparator.Length)..].Trim();
        return true;
    }

    public static IconSourceSpec Parse(string? value, string? fallbackPath = null)
    {
        var raw = value?.Trim().Trim('"') ?? string.Empty;
        if (raw.Length == 0)
        {
            return new IconSourceSpec(NormalizeFilePath(fallbackPath), 0);
        }

        // 打包应用令牌不是文件系统路径：按“无本地图标路径”处理，
        // 让 TryGetTargetPath / 迁移器不会把 aumid:... 误当成 exe 目标路径。
        if (raw.StartsWith(PackagedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return default;
        }

        // ",0" / ",12"：只有索引，图标文件由调用方回退提供（常见于快捷方式 IconLocation 为 ",0"）。
        if (raw[0] == ',')
        {
            return new IconSourceSpec(NormalizeFilePath(fallbackPath), ParseIndex(raw[1..]));
        }

        var comma = raw.LastIndexOf(',');
        if (comma > 0 && int.TryParse(raw[(comma + 1)..].Trim(), out var index))
        {
            var pathPart = NormalizeFilePath(raw[..comma]);
            return new IconSourceSpec(
                pathPart.Length == 0 ? NormalizeFilePath(fallbackPath) : pathPart,
                index);
        }

        return new IconSourceSpec(NormalizeFilePath(raw), 0);
    }

    /// <summary>
    /// 把快捷方式的 System.Link.IconLocation 与目标 exe 组合成图标来源。
    /// IconLocation 形如 <c>"C:\app\app.ico,0"</c>、<c>",0"</c> 或空。
    /// </summary>
    public static IconSourceSpec FromShortcut(string? targetPath, string? iconLocation)
    {
        var target = NormalizeFilePath(targetPath);
        var raw = iconLocation?.Trim().Trim('"') ?? string.Empty;
        if (raw.Length == 0)
        {
            return new IconSourceSpec(target, 0);
        }

        if (raw[0] == ',')
        {
            return new IconSourceSpec(target, ParseIndex(raw[1..]));
        }

        var comma = raw.LastIndexOf(',');
        if (comma > 0 && int.TryParse(raw[(comma + 1)..].Trim(), out var index))
        {
            var iconPath = NormalizeFilePath(raw[..comma]);
            return new IconSourceSpec(iconPath.Length == 0 ? target : iconPath, index);
        }

        var onlyPath = NormalizeFilePath(raw);
        return new IconSourceSpec(onlyPath.Length == 0 ? target : onlyPath, 0);
    }

    /// <summary>序列化为 <c>path,index</c>；空来源返回空串。</summary>
    public string ToToken()
    {
        if (string.IsNullOrEmpty(Path))
        {
            return string.Empty;
        }

        return $"{Path},{Index}";
    }

    // 负索引不是非法值：Shell 图标位置允许多种负数形式（如 imageres.dll,-114），
    // 表示资源 ID，而不是数组下标；必须原样保留并参与缓存键。
    private static int ParseIndex(string value) =>
        int.TryParse(value.Trim(), out var index) ? index : 0;

    private static string NormalizeFilePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var expanded = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        try
        {
            return System.IO.Path.GetFullPath(expanded);
        }
        catch
        {
            return expanded;
        }
    }
}
