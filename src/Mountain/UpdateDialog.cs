using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Mountain.Services;

namespace Mountain;

/// <summary>版本更新弹窗：立即更新 / 稍后 + “不再接收此版本更新”复选框。</summary>
internal static class UpdateDialog
{
    private static int _isShowing;

    public static async Task ShowAsync(XamlRoot xamlRoot, UpdateInfo info, UpdateService updates)
    {
        // 同一时刻只允许一个更新提示（启动时的自动检查与设置页的“检查更新”可能撞在一起）。
        if (Interlocked.Exchange(ref _isShowing, 1) == 1)
        {
            return;
        }

        try
        {
            await ShowCoreAsync(xamlRoot, info, updates);
        }
        finally
        {
            Volatile.Write(ref _isShowing, 0);
        }
    }

    private static async Task ShowCoreAsync(XamlRoot xamlRoot, UpdateInfo info, UpdateService updates)
    {
        var notes = string.IsNullOrWhiteSpace(info.Notes) ? "暂无更新说明。" : info.Notes.Trim();

        var body = new StackPanel { Spacing = 10, MaxWidth = 520 };
        body.Children.Add(new TextBlock
        {
            Text = $"当前版本 v{updates.CurrentVersion}  →  新版本 v{info.Version}",
            FontSize = 13,
            Opacity = 0.85
        });
        body.Children.Add(new TextBlock
        {
            Text = "更新内容",
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 0)
        });
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 220,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = notes, TextWrapping = TextWrapping.Wrap, FontSize = 13 }
        });

        var skipBox = new CheckBox
        {
            Content = "不再接收此版本更新",
            Margin = new Thickness(0, 8, 0, 0)
        };
        AutomationProperties.SetName(skipBox, "不再接收此版本更新");
        body.Children.Add(skipBox);

        var dialog = new ContentDialog
        {
            Title = $"发现新版本 v{info.Version}",
            Content = body,
            PrimaryButtonText = "立即更新",
            CloseButtonText = "稍后",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot
        };

        var result = await dialog.ShowAsync();
        if (skipBox.IsChecked == true)
        {
            updates.SkipVersion(info.Version);
        }

        if (result == ContentDialogResult.Primary)
        {
            await DownloadAndInstallAsync(xamlRoot, info, updates);
        }
    }

    private static async Task DownloadAndInstallAsync(XamlRoot xamlRoot, UpdateInfo info, UpdateService updates)
    {
        var status = new TextBlock
        {
            Text = $"正在下载 v{info.Version}…",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        };
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            IsIndeterminate = true
        };
        var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
        panel.Children.Add(status);
        panel.Children.Add(progressBar);
        panel.Children.Add(new TextBlock
        {
            Text = "下载完成后会自动覆盖安装并重新启动 Mountain。",
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap
        });

        var progressDialog = new ContentDialog
        {
            Title = "正在更新 Mountain",
            Content = panel,
            XamlRoot = xamlRoot
        };

        var progress = new Progress<double>(p =>
        {
            progressBar.IsIndeterminate = false;
            progressBar.Value = Math.Round(p * 100);
            status.Text = $"正在下载 v{info.Version}… {progressBar.Value:0}%";
        });

        var showTask = progressDialog.ShowAsync();
        string? installerPath = null;
        Exception? error = null;
        try
        {
            installerPath = await updates.DownloadInstallerAsync(info, progress);
            status.Text = "下载完成，正在启动安装程序…";
        }
        catch (Exception ex)
        {
            error = ex;
        }

        progressDialog.Hide();
        try
        {
            await showTask;
        }
        catch
        {
            // 忽略弹窗关闭异常
        }

        if (error is not null || installerPath is null)
        {
            await ShowErrorAsync(xamlRoot, $"更新失败：{error?.Message ?? "未获取到安装包"}");
            return;
        }

        try
        {
            UpdateService.LaunchInstallerAfterExit(installerPath, Environment.ProcessId, App.OwnerProcessId);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(xamlRoot, $"无法启动更新安装程序：{ex.Message}");
            return;
        }

        // 退出当前进程（排到当前调用栈返回之后，避免在弹窗异步回调里直接 Application.Exit 的竞态）。
        // 助手进程会等本进程完全退出后再静默覆盖安装，并由 /RELAUNCH=1 自动启动新版本。
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.TryEnqueue(App.ExitForUpdate);
    }

    private static async Task ShowErrorAsync(XamlRoot xamlRoot, string message)
    {
        try
        {
            var dialog = new ContentDialog
            {
                Title = "更新失败",
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                CloseButtonText = "确定",
                XamlRoot = xamlRoot
            };
            await dialog.ShowAsync();
        }
        catch
        {
            // 忽略
        }
    }
}
