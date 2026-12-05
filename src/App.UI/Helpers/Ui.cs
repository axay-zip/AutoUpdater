using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AutoUpdater.UI.Helpers;

/// <summary>Static helpers used from x:Bind function bindings (no IValueConverter boilerplate).</summary>
public static class Ui
{
    private static readonly Dictionary<string, SolidColorBrush> BrushCache = [];

    public static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility VisibleIfText(string? value) => string.IsNullOrWhiteSpace(value) ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility VisibleIfAny(int count) => count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public static bool Not(bool value) => !value;

    /// <summary>"#RRGGBB" or "#AARRGGBB" to a cached brush.</summary>
    public static SolidColorBrush Brush(string? hex)
    {
        hex ??= "#3B4A5C";
        if (BrushCache.TryGetValue(hex, out var cached))
        {
            return cached;
        }

        var h = hex.TrimStart('#');
        byte a = 255;
        if (h.Length == 8)
        {
            a = Convert.ToByte(h[..2], 16);
            h = h[2..];
        }

        var color = h.Length == 6
            ? Color.FromArgb(a, Convert.ToByte(h[..2], 16), Convert.ToByte(h[2..4], 16), Convert.ToByte(h[4..6], 16))
            : Colors.SlateGray;
        var brush = new SolidColorBrush(color);
        BrushCache[hex] = brush;
        return brush;
    }

    public static string Bytes(ulong bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1)
        {
            v /= 1024;
            i++;
        }

        return $"{v:0.#} {units[i]}";
    }
}
