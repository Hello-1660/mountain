using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Mountain;

/// <summary>统一设置对话框：启动方式（单击/双击） + Dock 图标大小/间距。</summary>
public static class SettingsDialog
{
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
