using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mountain.Models;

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

    public AppIconView()
    {
        InitializeComponent();
    }

    private static void OnEntryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((AppIconView)d).Update();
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
