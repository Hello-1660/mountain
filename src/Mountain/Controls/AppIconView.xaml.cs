using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mountain.Models;
using System.ComponentModel;

namespace Mountain.Controls;

/// <summary>
/// 应用图标显示：优先真实图标，缺失时回退到 Segoe 字形 + 强调底色，失效项加角标。
/// 通过依赖属性接收 AppEntry，便于 XAML 绑定。
/// </summary>
public sealed partial class AppIconView : UserControl
{
    public static readonly DependencyProperty EntryProperty =
        DependencyProperty.Register(nameof(Entry), typeof(AppEntry), typeof(AppIconView),
            new PropertyMetadata(null, OnEntryChanged));

    public AppEntry? Entry
    {
        get => (AppEntry?)GetValue(EntryProperty);
        set => SetValue(EntryProperty, value);
    }

    /// <summary>Dock 风格：图标填满圆角方块（macOS Dock 样式），默认 false 为网格样式。</summary>
    public static readonly DependencyProperty DockStyleProperty =
        DependencyProperty.Register(nameof(DockStyle), typeof(bool), typeof(AppIconView),
            new PropertyMetadata(false, OnDockStyleChanged));

    public bool DockStyle
    {
        get => (bool)GetValue(DockStyleProperty);
        set => SetValue(DockStyleProperty, value);
    }

    private static void OnDockStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (AppIconView)d;
        view.ApplyDockStyle();
        view.Update();
    }

    public AppIconView()
    {
        InitializeComponent();
        ApplyDockStyle();
    }

    private AppEntry? _subscribedEntry;

    private void ApplyDockStyle()
    {
        if (DockStyle)
        {
            // Win11 任务栏风格：图标居中、无底色块（Windows 图标自带方形底，
            // 撑满方块会变成一排彩色色块，很难看）
            var radius = new Microsoft.UI.Xaml.CornerRadius(6);
            Root.CornerRadius = radius;
            AccentBackground.CornerRadius = radius;
            Root.Background = null;
            RealIcon.Stretch = Stretch.Uniform;
        }
        else
        {
            var radius = new Microsoft.UI.Xaml.CornerRadius(8);
            Root.CornerRadius = radius;
            AccentBackground.CornerRadius = radius;
            Root.Background = null;
            RealIcon.Stretch = Stretch.Uniform;
        }
    }

    private static void OnEntryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (AppIconView)d;

        // 图标是异步生成后回填到 Entry.IconPath 的；只读一次会让先显示的字形回退永远不换成真图标。
        // 订阅条目属性变化，IconPath / 有效性回填后立即刷新显示。
        if (view._subscribedEntry is not null)
        {
            view._subscribedEntry.PropertyChanged -= view.OnEntryPropertyChanged;
        }

        view._subscribedEntry = view.Entry;
        if (view._subscribedEntry is not null)
        {
            view._subscribedEntry.PropertyChanged += view.OnEntryPropertyChanged;
        }

        view.Update();
    }

    private void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppEntry.IconPath) ||
            e.PropertyName == nameof(AppEntry.IsValid) ||
            e.PropertyName == nameof(AppEntry.IconGlyph))
        {
            Update();
        }
    }

    private void Update()
    {
        var entry = Entry;
        if (entry is null)
        {
            return;
        }

        // 真实图标
        if (!string.IsNullOrEmpty(entry.IconPath) && File.Exists(entry.IconPath))
        {
            RealIcon.Source = new BitmapImage(new Uri(entry.IconPath));
            RealIcon.Visibility = Visibility.Visible;
            Fallback.Visibility = Visibility.Collapsed;
        }
        else
        {
            RealIcon.Visibility = Visibility.Collapsed;
            Fallback.Visibility = Visibility.Visible;
            GlyphIcon.Glyph = string.IsNullOrEmpty(entry.IconGlyph) ? "\uE7F0" : entry.IconGlyph;

            if (!string.IsNullOrEmpty(entry.IconAccent))
            {
                AccentBackground.Background = ParseBrush(entry.IconAccent);
            }
        }

        InvalidBadge.Visibility = entry.IsValid ? Visibility.Collapsed : Visibility.Visible;
    }

    private static Brush ParseBrush(string hex)
    {
        try
        {
            var color = Microsoft.UI.ColorHelper.FromArgb(
                0xFF,
                Convert.ToByte(hex.Substring(1, 2), 16),
                Convert.ToByte(hex.Substring(3, 2), 16),
                Convert.ToByte(hex.Substring(5, 2), 16));
            return new SolidColorBrush(color);
        }
        catch
        {
            return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }
}
