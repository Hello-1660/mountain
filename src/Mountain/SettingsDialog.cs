using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel;

namespace Mountain;

/// <summary>统一设置对话框：启动方式（单击/双击） + Dock 图标大小/间距 + 开机自启。</summary>
public static class SettingsDialog
{
    private const string StartupTaskId = "MountainStartup";

    public static async Task ShowAsync(XamlRoot xamlRoot)
    {
        var services = App.Services;
        var dockVm = App.Dock?.ViewModel;
        var ui = services?.Store.LoadStore().Ui;

        bool currentDoubleClick = ui?.LaunchOnDoubleClick == true;
        dockVm?.BeginEditAppearance();

        var singleRadio = new RadioButton
        {
            Content = "单击启动",
            GroupName = "LaunchMode",
            IsChecked = !currentDoubleClick
        };
        var doubleRadio = new RadioButton
        {
            Content = "双击启动",
            GroupName = "LaunchMode",
            IsChecked = currentDoubleClick
        };

        var iconSlider = new Slider
        {
            Minimum = 28, Maximum = 64, StepFrequency = 2,
            TickFrequency = 4,
            Value = dockVm?.IconSize ?? ui?.DockIconSize ?? 44,
            Header = "Dock 图标大小"
        };
        var spacingSlider = new Slider
        {
            Minimum = 0, Maximum = 24, StepFrequency = 2,
            TickFrequency = 4,
            Value = dockVm?.ItemSpacing ?? ui?.DockSpacing ?? 10,
            Header = "Dock 图标间距"
        };

        // 实时预览
        iconSlider.ValueChanged += (_, args) =>
        {
            if (dockVm is not null) dockVm.IconSize = (int)args.NewValue;
        };
        spacingSlider.ValueChanged += (_, args) =>
        {
            if (dockVm is not null) dockVm.ItemSpacing = (int)args.NewValue;
        };

        // 开机自启（StartupTask，manifest 里已声明 MountainStartup）
        StartupTask? startupTask = null;
        try
        {
            startupTask = await StartupTask.GetAsync(StartupTaskId);
        }
        catch
        {
            // 非打包运行等场景取不到启动任务
        }

        var startupToggle = new ToggleSwitch
        {
            Header = "开机自动启动",
            OnContent = "开",
            OffContent = "关",
            IsOn = startupTask?.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy,
            IsEnabled = startupTask is not null
        };
        var startupHint = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.65,
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap
        };

        bool startupSyncing = false;
        startupToggle.Toggled += async (_, _) =>
        {
            if (startupSyncing || startupTask is null)
            {
                return;
            }

            startupSyncing = true;
            try
            {
                if (startupToggle.IsOn)
                {
                    var state = await startupTask.RequestEnableAsync();
                    if (state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy)
                    {
                        startupHint.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        startupToggle.IsOn = false;
                        startupHint.Text = state == StartupTaskState.DisabledByUser
                            ? "系统任务管理器里禁用了本应用的自启动，请到「任务管理器 → 启动应用」里允许。"
                            : "系统策略不允许开机自启。";
                        startupHint.Visibility = Visibility.Visible;
                    }
                }
                else
                {
                    startupTask.Disable();
                    startupHint.Visibility = Visibility.Collapsed;
                }
            }
            catch
            {
                startupToggle.IsOn = false;
            }
            finally
            {
                startupSyncing = false;
            }
        };

        var startupSection = new StackPanel { Spacing = 2 };
        startupSection.Children.Add(startupToggle);
        startupSection.Children.Add(startupHint);

        var launchRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        launchRow.Children.Add(singleRadio);
        launchRow.Children.Add(doubleRadio);

        var launchSection = new StackPanel { Spacing = 6 };
        launchSection.Children.Add(new TextBlock { Text = "启动方式", FontSize = 12, Opacity = 0.7 });
        launchSection.Children.Add(launchRow);

        var panel = new StackPanel { Spacing = 16, MinWidth = 320 };
        panel.Children.Add(launchSection);
        panel.Children.Add(iconSlider);
        panel.Children.Add(spacingSlider);
        panel.Children.Add(startupSection);

        var dialog = new ContentDialog
        {
            Title = "设置",
            Content = panel,
            PrimaryButtonText = "确定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            if (services is not null)
            {
                var store = services.Store.LoadStore();
                store.Ui.LaunchOnDoubleClick = doubleRadio.IsChecked == true;
                store.Ui.DockIconSize = (int)iconSlider.Value;
                store.Ui.DockSpacing = (int)spacingSlider.Value;
                services.Store.SaveStore(store);
            }

            if (dockVm is not null)
            {
                dockVm.IconSize = (int)iconSlider.Value;
                dockVm.ItemSpacing = (int)spacingSlider.Value;
            }
        }
        else if (dockVm is not null)
        {
            // 取消：还原到编辑前的值
            dockVm.IconSize = (int)dockVm.IconSizeDraft;
            dockVm.ItemSpacing = (int)dockVm.ItemSpacingDraft;
        }
    }
}
