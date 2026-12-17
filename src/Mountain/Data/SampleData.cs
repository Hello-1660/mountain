using Mountain.Models;

namespace Mountain.Data;

/// <summary>
/// UI 开发阶段的示例数据。后端扫描服务完成后由真实数据替换。
/// 这里刻意混合 Win32 / 商店应用、有图标/无图标、有效/失效等情形，
/// 以便 UI 阶段能覆盖各种显示状态。
/// </summary>
public static class SampleData
{
    /// <summary>
    /// 示例应用目录。Id 用 AUMID（商店）或规范化路径（Win32）。
    /// </summary>
    public static List<AppEntry> CreateEntries() => new()
    {
        // ---- 常用 Win32 程序 ----
        new AppEntry
        {
            Id = @"c:\program files\google\chrome\application\chrome.exe",
            DisplayName = "Google Chrome",
            OriginalName = "Google Chrome",
            Kind = AppEntryKind.Win32,
            Path = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            Source = "开始菜单",
            IconGlyph = "\uE7F4",
            IconAccent = "#4285F4",
            IsValid = true
        },
        new AppEntry
        {
            Id = @"c:\program files\microsoft vs code\code.exe",
            DisplayName = "Visual Studio Code",
            OriginalName = "Visual Studio Code",
            Kind = AppEntryKind.Win32,
            Path = @"C:\Program Files\Microsoft VS Code\Code.exe",
            Source = "桌面",
            IconGlyph = "\uE8A5",
            IconAccent = "#007ACC",
            IsValid = true
        },
        new AppEntry
        {
            Id = @"c:\program files (x86)\tencent\wechat\wechat.exe",
            DisplayName = "微信",
            OriginalName = "微信",
            Kind = AppEntryKind.Win32,
            Path = @"C:\Program Files (x86)\Tencent\WeChat\WeChat.exe",
            Source = "桌面",
            IconGlyph = "\uE8AA",
            IconAccent = "#07C160",
            IsValid = true
        },
        new AppEntry
        {
            Id = @"c:\program files\microsoft\edge\application\msedge.exe",
            DisplayName = "Microsoft Edge",
            OriginalName = "Microsoft Edge",
            Kind = AppEntryKind.Win32,
            Path = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            Source = "开始菜单",
            IconGlyph = "\uE774",
            IconAccent = "#0F6CBD",
            IsValid = true
        },
        new AppEntry
        {
            Id = @"c:\program files\notepad++\notepad++.exe",
            DisplayName = "Notepad++",
            OriginalName = "Notepad++",
            Kind = AppEntryKind.Win32,
            Path = @"C:\Program Files\Notepad++\notepad++.exe",
            Source = "开始菜单",
            IconGlyph = "\uE8A5",
            IconAccent = "#90CC60",
            IsValid = true
        },
        new AppEntry
        {
            Id = @"c:\program files\7-zip\7zfm.exe",
            DisplayName = "7-Zip 文件管理器",
            OriginalName = "7-Zip File Manager",
            Alias = "压缩解压",
            Kind = AppEntryKind.Win32,
            Path = @"C:\Program Files\7-Zip\7zfm.exe",
            Source = "开始菜单",
            IconGlyph = "\uE7B8",
            IconAccent = "#F5CD30",
            IsValid = true
        },
        new AppEntry
        {
            Id = @"c:\program files\spotify\spotify.exe",
            DisplayName = "Spotify",
            OriginalName = "Spotify",
            Kind = AppEntryKind.Win32,
            Path = @"C:\Program Files\Spotify\spotify.exe",
            Source = "开始菜单",
            IconGlyph = "\uE8D6",
            IconAccent = "#1DB954",
            IsValid = true
        },
        new AppEntry
        {
            Id = @"c:\tools\old-app\old.exe",
            DisplayName = "旧版工具（目标已失效）",
            OriginalName = "Old Utility",
            Kind = AppEntryKind.Win32,
            Path = @"C:\Tools\OldApp\old.exe",
            Source = "手动添加",
            IconGlyph = "\uE7F8",
            IsValid = false
        },

        // ---- 商店应用（只有 AUMID，无 exe 路径）----
        new AppEntry
        {
            Id = "Microsoft.WindowsStore_8wekyb3d8bbwe!App",
            Aumid = "Microsoft.WindowsStore_8wekyb3d8bbwe!App",
            DisplayName = "Microsoft Store",
            OriginalName = "Microsoft Store",
            Kind = AppEntryKind.Packaged,
            Source = "PackageManager",
            IconGlyph = "\uE7F0",
            IconAccent = "#0078D4",
            IsValid = true
        },
        new AppEntry
        {
            Id = "Microsoft.Windows.Photos_8wekyb3d8bbwe!App",
            Aumid = "Microsoft.Windows.Photos_8wekyb3d8bbwe!App",
            DisplayName = "照片",
            OriginalName = "照片",
            Kind = AppEntryKind.Packaged,
            Source = "AppsFolder",
            IconGlyph = "\uE8B0",
            IconAccent = "#C239B3",
            IsValid = true
        },
        new AppEntry
        {
            Id = "Microsoft.XboxGamingOverlay_8wekyb3d8bbwe!App",
            Aumid = "Microsoft.XboxGamingOverlay_8wekyb3d8bbwe!App",
            DisplayName = "Xbox 游戏栏",
            OriginalName = "Xbox Game Bar",
            Kind = AppEntryKind.Packaged,
            Source = "PackageManager",
            IconGlyph = "\uE7FC",
            IconAccent = "#107C10",
            IsValid = true
        },
        new AppEntry
        {
            Id = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
            Aumid = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
            DisplayName = "计算器",
            OriginalName = "计算器",
            Kind = AppEntryKind.Packaged,
            Source = "AppsFolder",
            IconGlyph = "\uE8EF",
            IconAccent = "#5B5B5B",
            IsValid = true
        },
        new AppEntry
        {
            Id = "Microsoft.ScreenSketch_8wekyb3d8bbwe!App",
            Aumid = "Microsoft.ScreenSketch_8wekyb3d8bbwe!App",
            DisplayName = "截图和草图",
            OriginalName = "截图和草图",
            Kind = AppEntryKind.Packaged,
            Source = "AppsFolder",
            IconGlyph = "\uED15",
            IconAccent = "#8764B8",
            IsValid = true
        },

        // ---- 其它工具 ----
        new AppEntry
        {
            Id = @"c:\program files\git\git-bash.exe",
            DisplayName = "Git Bash",
            OriginalName = "Git Bash",
            Kind = AppEntryKind.Win32,
            Path = @"C:\Program Files\Git\git-bash.exe",
            Source = "开始菜单",
            IconGlyph = "\uE8A5",
            IsValid = true
        },
        new AppEntry
        {
            Id = @"c:\program files\adobe\acrobat dc\acrobat\acrobat.exe",
            DisplayName = "Adobe Acrobat",
            OriginalName = "Adobe Acrobat",
            Kind = AppEntryKind.Win32,
            Path = @"C:\Program Files\Adobe\Acrobat DC\Acrobat\Acrobat.exe",
            Source = "桌面",
            IconGlyph = "\uE8A5",
            IconAccent = "#EB1C24",
            IsValid = true
        }
    };

    /// <summary>
    /// 示例分组。便捷启动用内置 Id，另有两个自定义分组。
    /// </summary>
    public static List<AppGroup> CreateGroups() => new()
    {
        new AppGroup
        {
            Id = BuiltInGroups.Pinned,
            Name = "便捷启动",
            IsBuiltIn = true,
            EntryIds = new()
            {
                @"c:\program files\google\chrome\application\chrome.exe",
                @"c:\program files\microsoft vs code\code.exe",
                @"c:\program files (x86)\tencent\wechat\wechat.exe",
                @"c:\program files\microsoft\edge\application\msedge.exe",
                "Microsoft.WindowsStore_8wekyb3d8bbwe!App",
                @"c:\program files\spotify\spotify.exe"
            }
        },
        new AppGroup
        {
            Id = "group-dev",
            Name = "开发工具",
            IsBuiltIn = false,
            EntryIds = new()
            {
                @"c:\program files\microsoft vs code\code.exe",
                @"c:\program files\git\git-bash.exe",
                @"c:\program files\notepad++\notepad++.exe"
            }
        },
        new AppGroup
        {
            Id = "group-design",
            Name = "设计创作",
            IsBuiltIn = false,
            EntryIds = new()
            {
                "Microsoft.Windows.Photos_8wekyb3d8bbwe!App",
                "Microsoft.ScreenSketch_8wekyb3d8bbwe!App",
                @"c:\program files\adobe\acrobat dc\acrobat\acrobat.exe"
            }
        }
    };

    /// <summary>
    /// 示例使用记录。最近/最多分组由此派生。
    /// </summary>
    public static List<UsageRecord> CreateUsage() => new()
    {
        new UsageRecord { EntryId = @"c:\program files\microsoft vs code\code.exe", LaunchCount = 128, LastLaunchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000L * 60 * 12, DisplayNameSnapshot = "Visual Studio Code" },
        new UsageRecord { EntryId = @"c:\program files\google\chrome\application\chrome.exe", LaunchCount = 342, LastLaunchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000L * 60 * 45, DisplayNameSnapshot = "Google Chrome" },
        new UsageRecord { EntryId = @"c:\program files (x86)\tencent\wechat\wechat.exe", LaunchCount = 256, LastLaunchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000L * 60 * 60 * 3, DisplayNameSnapshot = "微信" },
        new UsageRecord { EntryId = "Microsoft.WindowsStore_8wekyb3d8bbwe!App", LaunchCount = 18, LastLaunchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000L * 60 * 60 * 8, DisplayNameSnapshot = "Microsoft Store" },
        new UsageRecord { EntryId = @"c:\program files\spotify\spotify.exe", LaunchCount = 64, LastLaunchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000L * 60 * 60 * 26, DisplayNameSnapshot = "Spotify" },
        new UsageRecord { EntryId = @"c:\program files\microsoft\edge\application\msedge.exe", LaunchCount = 91, LastLaunchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000L * 60 * 60 * 50, DisplayNameSnapshot = "Microsoft Edge" }
    };
}
