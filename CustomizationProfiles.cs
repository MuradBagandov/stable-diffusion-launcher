using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class CustomizationProfile
{
    public string Name { get; set; }
    public Dictionary<string, object> Defaults { get; set; } = new Dictionary<string, object>(StringComparer.Ordinal);
    public Dictionary<string, object> Appearance { get; set; } = new Dictionary<string, object>(StringComparer.Ordinal);

    internal Dictionary<string, object> ValuesFor(CustomizationEntry entry) { return entry.IsAppearance ? Appearance : Defaults; }
}

internal static class CustomizationProfiles
{
    private static readonly string Location = Path.Combine(Path.GetDirectoryName(LauncherState.Location), "customization-profiles.json");
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

    internal static List<CustomizationProfile> Read() { return Parse(ReadBytes()); }

    internal static void Save(CustomizationProfile profile, bool replace)
    {
        Write(items =>
        {
            int position = Find(items, profile.Name);
            if (replace)
            {
                if (position < 0) throw new InvalidOperationException("Профиль конфигурации больше не существует.");
                items[position] = profile;
            }
            else
            {
                if (position >= 0) throw new InvalidOperationException("Профиль конфигурации с таким названием уже существует.");
                items.Add(profile);
            }
        });
    }

    internal static void Rename(string oldName, string newName)
    {
        Write(items =>
        {
            int current = Find(items, oldName);
            int match = Find(items, newName);
            if (current < 0) throw new InvalidOperationException("Профиль конфигурации больше не существует.");
            if (match >= 0 && current != match) throw new InvalidOperationException("Профиль конфигурации с таким названием уже существует.");
            items[current].Name = newName;
        });
    }

    internal static void Delete(string name)
    {
        Write(items =>
        {
            int current = Find(items, name);
            if (current >= 0) items.RemoveAt(current);
        });
    }

    private static int Find(List<CustomizationProfile> items, string name)
    {
        return items.FindIndex(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static void Write(Action<List<CustomizationProfile>> change)
    {
        byte[] before = ReadBytes();
        var items = Parse(before);
        change(items);
        Directory.CreateDirectory(Path.GetDirectoryName(Location));
        byte[] data = Utf8.GetBytes(WebUiCustomizationFile.Json(items));
        AtomicFile.Write(Location, data, () =>
        {
            byte[] current = ReadBytes();
            if (before == null ? current != null : current == null || !before.SequenceEqual(current))
                throw new IOException("Список профилей изменился. Откройте меню профилей заново.");
        });
    }

    private static byte[] ReadBytes()
    {
        try { return File.ReadAllBytes(Location); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static List<CustomizationProfile> Parse(byte[] data)
    {
        if (data == null) return new List<CustomizationProfile>();
        try
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
            var profiles = serializer.Deserialize<List<CustomizationProfile>>(Utf8.GetString(data).TrimStart('\ufeff'));
            if (profiles == null || profiles.Any(item => item == null || string.IsNullOrWhiteSpace(item.Name) ||
                item.Defaults == null || item.Appearance == null) ||
                profiles.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != profiles.Count)
                throw new FormatException("Неверный список профилей конфигурации.");
            return profiles;
        }
        catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException || exception is FormatException)
        {
            throw new InvalidDataException("Не удалось прочитать файл профилей конфигурации. " + Location, exception);
        }
    }
}
