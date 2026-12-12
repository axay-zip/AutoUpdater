using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace AutoUpdater.UI.Helpers;

/// <summary>
/// Turns a Windows DisplayIcon value into PNG bytes off the UI thread.
/// Initials stay on the row until an icon actually loads.
/// </summary>
public static class AppIconLoader
{
    private static readonly ConcurrentDictionary<string, byte[]?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static byte[]? TryGetPng(string? displayIcon)
    {
        var path = Resolve(displayIcon);
        if (path is null)
        {
            return null;
        }

        if (Cache.TryGetValue(path, out var cached))
        {
            return cached;
        }

        try
        {
            using var icon = Icon.ExtractAssociatedIcon(path);
            if (icon is null)
            {
                Cache[path] = null;
                return null;
            }

            using var bitmap = icon.ToBitmap();
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            var png = stream.ToArray();
            Cache[path] = png;
            return png;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.Runtime.InteropServices.ExternalException)
        {
            Cache[path] = null;
            return null;
        }
    }

    public static async Task<BitmapImage?> ToImageAsync(byte[] png)
    {
        var image = new BitmapImage();
        using var stream = new InMemoryRandomAccessStream();
        var writer = new DataWriter(stream);
        writer.WriteBytes(png);
        await writer.StoreAsync();
        writer.DetachStream();
        stream.Seek(0);
        await image.SetSourceAsync(stream);
        return image;
    }

    /// <summary>DisplayIcon is often <c>C:\App\app.exe,0</c> or a quoted path.</summary>
    internal static string? Resolve(string? displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon))
        {
            return null;
        }

        var text = Environment.ExpandEnvironmentVariables(displayIcon.Trim());
        if (text.Length >= 2 && text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            text = end > 1 ? text[1..end] : text.Trim('"');
        }
        else
        {
            var comma = text.LastIndexOf(',');
            if (comma > 2 && int.TryParse(text[(comma + 1)..], out _))
            {
                text = text[..comma].Trim().Trim('"');
            }
        }

        return File.Exists(text) ? text : null;
    }
}
