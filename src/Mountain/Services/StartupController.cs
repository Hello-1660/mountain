using Microsoft.Win32;
using Windows.ApplicationModel;

namespace Mountain.Services;

/// <summary>开机自启状态（MSIX StartupTask 与未打包注册表 Run 项的统一结果）。</summary>
public enum StartupState
{
    Enabled,
    Disabled,
    DisabledByUser,
    DisabledByPolicy
}

/// <summary>
/// 开机自启统一入口：MSIX 打包用 StartupTask；未打包 exe 用
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run（Mountain = "exe 路径"）。
/// </summary>
public sealed class StartupController
{
    private const string StartupTaskId = "MountainStartup";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "Mountain";

    private readonly StartupTask? _task;

    private StartupController(StartupTask task) => _task = task;

    private StartupController()
    {
    }

    public static async Task<StartupController?> CreateAsync()
    {
        if (AppEnvironment.IsPackaged)
        {
            try
            {
                var task = await StartupTask.GetAsync(StartupTaskId);
                return new StartupController(task);
            }
            catch
            {
                return null;
            }
        }

        return new StartupController();
    }

    public StartupState State
    {
        get
        {
            if (_task is not null)
            {
                return _task.State switch
                {
                    StartupTaskState.Enabled => StartupState.Enabled,
                    StartupTaskState.DisabledByUser => StartupState.DisabledByUser,
                    StartupTaskState.DisabledByPolicy => StartupState.DisabledByPolicy,
                    _ => StartupState.Disabled
                };
            }

            return IsRunEntryEnabled() ? StartupState.Enabled : StartupState.Disabled;
        }
    }

    public bool IsEnabled => State == StartupState.Enabled;

    public async Task<StartupState> RequestEnableAsync()
    {
        if (_task is not null)
        {
            return await _task.RequestEnableAsync() switch
            {
                StartupTaskState.Enabled => StartupState.Enabled,
                StartupTaskState.DisabledByUser => StartupState.DisabledByUser,
                StartupTaskState.DisabledByPolicy => StartupState.DisabledByPolicy,
                _ => StartupState.Disabled
            };
        }

        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                return StartupState.Disabled;
            }

            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return StartupState.Disabled;
            }

            key.SetValue(RunValueName, $"\"{exe}\"", RegistryValueKind.String);
            return IsRunEntryEnabled() ? StartupState.Enabled : StartupState.Disabled;
        }
        catch
        {
            return StartupState.Disabled;
        }
    }

    public void Disable()
    {
        if (_task is not null)
        {
            _task.Disable();
            return;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        catch
        {
            // 忽略
        }
    }

    private static bool IsRunEntryEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(RunValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }
}
