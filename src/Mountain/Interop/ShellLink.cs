namespace Mountain.Interop;

/// <summary>
/// .lnk 解析结果。
/// </summary>
public sealed class ShortcutInfo
{
    public string? TargetPath { get; set; }
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? IconLocation { get; set; }
    public int ShowCommand { get; set; }
}

/// <summary>
/// 用 Shell.Application COM（后期绑定）解析 .lnk，读取 Shell 属性而非手写 IShellLink vtable，
/// 避免接口签名偏差导致的访问违规。读取 System.Link.* 标准属性。
/// </summary>
public static class ShellLinkFactory
{
    public static ShortcutInfo? Resolve(string lnkPath)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null)
            {
                return null;
            }

            dynamic shell = Activator.CreateInstance(shellType)!;
            try
            {
                var dir = System.IO.Path.GetDirectoryName(lnkPath);
                var name = System.IO.Path.GetFileName(lnkPath);
                if (string.IsNullOrEmpty(dir))
                {
                    return null;
                }

                dynamic folder = shell.NameSpace(dir);
                if (folder is null)
                {
                    return null;
                }

                dynamic item = folder.ParseName(name);
                if (item is null)
                {
                    return null;
                }

                var info = new ShortcutInfo
                {
                    TargetPath = AsString(item.ExtendedProperty("System.Link.TargetParsingPath"))
                                 ?? AsString(item.Path),
                    Arguments = AsString(item.ExtendedProperty("System.Link.Arguments")),
                    WorkingDirectory = AsString(item.ExtendedProperty("System.Link.WorkingDirectory")),
                    IconLocation = AsString(item.ExtendedProperty("System.Link.IconLocation"))
                };
                return info;
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
            }
        }
        catch
        {
            return null;
        }
    }

    private static string? AsString(object? value) => value as string;
}
