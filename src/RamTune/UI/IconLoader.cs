using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace RamTune.UI;

public static class IconLoader
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static void ClearCache()
    {
        lock (Cache) Cache.Clear();
    }

    public static ImageSource? Get(string? path, string exeName)
    {
        string key = string.IsNullOrEmpty(path) ? "exe:" + exeName : path;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
        }

        ImageSource? loaded = null;
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                using var icon = Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon != null)
                {
                    var source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, System.Windows.Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(32, 32));
                    source.Freeze();
                    loaded = source;
                }
            }
        }
        catch
        {
            loaded = null;
        }

        lock (Cache)
        {
            if (Cache.Count < 512) Cache[key] = loaded;
        }
        return loaded;
    }
}
