namespace Mountain.Models;

/// <summary>
/// 应用条目类型。决定启动方式与数据来源。
/// </summary>
public enum AppEntryKind
{
    /// <summary>传统 Win32 程序（.lnk / .exe），通过 CreateProcess / ShellExecute 启动。</summary>
    Win32,

    /// <summary>商店应用（UWP / MSIX），只有 AUMID，通过 IApplicationActivationManager 启动。</summary>
    Packaged,

    /// <summary>文件夹，通过 ShellExecute 在资源管理器打开。</summary>
    Folder,

    /// <summary>网址，通过 ShellExecute 用默认浏览器打开。</summary>
    Url,

    /// <summary>自定义命令/脚本。</summary>
    Command
}
