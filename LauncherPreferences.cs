using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

internal sealed class LauncherPreferences
{
    internal const double DefaultSplitFraction = 0.58;
    internal double SplitFraction = DefaultSplitFraction;
    internal double ResourceSplitFraction = 0.61;
    internal Rectangle WindowBounds;
    internal bool Maximized;
    internal bool GraphRam = true, GraphVram = true, GraphCpu = true, GraphGpu = true;
    internal readonly HashSet<string> Favorites = new HashSet<string>(StringComparer.Ordinal);
    internal readonly HashSet<string> HiddenResourceColumns = new HashSet<string>(StringComparer.Ordinal);
    internal readonly Dictionary<string, int> ResourceWidths = new Dictionary<string, int>(StringComparer.Ordinal);

    internal static string Location
    {
        get { return Path.Combine(Path.GetDirectoryName(LauncherState.Location), "preferences.txt"); }
    }

    internal static LauncherPreferences Read()
    {
        var preferences = new LauncherPreferences();
        if (!File.Exists(Location)) return preferences;
        bool sharedBoundsRead = false;

        foreach (string line in File.ReadLines(Location, Encoding.UTF8))
        {
            int separator = line.IndexOf('=');
            if (separator <= 0) continue;
            string key = line.Substring(0, separator);
            string value = line.Substring(separator + 1);
            switch (key)
            {
                case "split":
                case "resource-split":
                    if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double fraction)
                        && fraction > 0 && fraction < 1)
                    {
                        if (key == "split") preferences.SplitFraction = fraction;
                        else preferences.ResourceSplitFraction = fraction;
                    }
                    break;
                case "bounds":
                case "home-bounds":
                case "window-bounds":
                    if (key != "window-bounds" && sharedBoundsRead) break;
                    int[] coordinates = ParseBounds(value);
                    if (coordinates != null)
                    {
                        preferences.WindowBounds = new Rectangle(coordinates[0], coordinates[1], coordinates[2], coordinates[3]);
                        sharedBoundsRead = key == "window-bounds";
                    }
                    break;
                case "maximized":
                    preferences.Maximized = value == "1";
                    break;
                case "graph-ram":
                    preferences.GraphRam = value != "0";
                    break;
                case "graph-vram":
                    preferences.GraphVram = value != "0";
                    break;
                case "graph-cpu":
                    preferences.GraphCpu = value != "0";
                    break;
                case "graph-gpu":
                    preferences.GraphGpu = value != "0";
                    break;
                case "favorite":
                    if (value.StartsWith("--", StringComparison.Ordinal)) preferences.Favorites.Add(value);
                    break;
                case "resource-hidden":
                    preferences.HiddenResourceColumns.Add(value);
                    break;
                case "resource-width":
                    int comma = value.LastIndexOf(',');
                    if (comma > 0 && int.TryParse(value.Substring(comma + 1), out int width) && width >= 40 && width <= 32768)
                        preferences.ResourceWidths[value.Substring(0, comma)] = width;
                    break;
            }
        }
        return preferences;
    }

    private static int[] ParseBounds(string value)
    {
        string[] fields = value.Split(',');
        if (fields.Length != 4) return null;
        var numbers = new int[4];
        for (int i = 0; i < fields.Length; i++)
            if (!int.TryParse(fields[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[i]))
                return null;

        if (numbers[2] <= 0 || numbers[3] <= 0 ||
            (long)numbers[0] + numbers[2] > int.MaxValue || (long)numbers[1] + numbers[3] > int.MaxValue) return null;
        return numbers;
    }

    internal void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Location));
        var lines = new List<string>
        {
            "split=" + SplitFraction.ToString("R", CultureInfo.InvariantCulture),
            "resource-split=" + ResourceSplitFraction.ToString("R", CultureInfo.InvariantCulture),
            string.Format(CultureInfo.InvariantCulture, "window-bounds={0},{1},{2},{3}",
                WindowBounds.X, WindowBounds.Y, WindowBounds.Width, WindowBounds.Height),
            "maximized=" + (Maximized ? "1" : "0"),
            "graph-ram=" + (GraphRam ? "1" : "0"),
            "graph-vram=" + (GraphVram ? "1" : "0"),
            "graph-cpu=" + (GraphCpu ? "1" : "0"),
            "graph-gpu=" + (GraphGpu ? "1" : "0")
        };
        lines.AddRange(Favorites.OrderBy(name => name, StringComparer.Ordinal).Select(name => "favorite=" + name));
        lines.AddRange(HiddenResourceColumns.OrderBy(name => name, StringComparer.Ordinal).Select(name => "resource-hidden=" + name));
        lines.AddRange(ResourceWidths.OrderBy(item => item.Key, StringComparer.Ordinal)
            .Select(item => "resource-width=" + item.Key + "," + item.Value.ToString(CultureInfo.InvariantCulture)));
        AtomicFile.Write(Location, new UTF8Encoding(false).GetBytes(string.Join("\n", lines) + "\n"));
    }
}
