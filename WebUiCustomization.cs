using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class WebUiCustomizationFile
{
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    private readonly Dictionary<string, object> values;
    private readonly Dictionary<string, object> pending = new Dictionary<string, object>(StringComparer.Ordinal);
    private byte[] original;

    internal readonly string Path;
    internal string LoadError { get; private set; }
    internal bool Exists { get { return original != null; } }
    internal bool HasChanges { get { return pending.Count > 0; } }
    internal int ChangeCount { get { return pending.Count; } }
    internal string BackupPath { get { return Path + ".launcher.bak"; } }
    internal IEnumerable<string> Keys { get { return values.Keys.Concat(pending.Keys).Distinct(StringComparer.Ordinal); } }

    private WebUiCustomizationFile(string path)
    {
        Path = path;
        original = ReadBytes(path);
        values = new Dictionary<string, object>(StringComparer.Ordinal);
        if (original == null) return;
        try { values = Parse(original); }
        catch (InvalidDataException exception) { LoadError = exception.Message; }
    }

    internal static WebUiCustomizationFile Read(string path) { return new WebUiCustomizationFile(path); }

    private static byte[] ReadBytes(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static JavaScriptSerializer Serializer()
    {
        return new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
    }

    private static Dictionary<string, object> Parse(byte[] bytes)
    {
        try
        {
            string json = Utf8.GetString(bytes).TrimStart('\ufeff');
            var data = Serializer().DeserializeObject(json) as Dictionary<string, object>;
            if (data == null) throw new FormatException("Ожидается объект JSON.");
            return data;
        }
        catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException || exception is FormatException)
        {
            throw new InvalidDataException("Не удалось прочитать конфигурацию WebUI. Проверьте формат JSON и кодировку UTF-8.", exception);
        }
    }

    internal static object ParseValue(string text) { return Serializer().DeserializeObject(text); }
    internal static string Json(object value) { return Serializer().Serialize(value); }

    internal static bool IsNumber(object value)
    {
        return value is int || value is long || value is decimal || value is double || value is float;
    }

    internal static bool Same(object left, object right)
    {
        if (IsNumber(left) && IsNumber(right))
        {
            if (decimal.TryParse(Json(left), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal l) &&
                decimal.TryParse(Json(right), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal r)) return l == r;
        }
        return Json(left) == Json(right);
    }

    internal object Get(string key, object fallback = null)
    {
        return pending.TryGetValue(key, out object edited) || values.TryGetValue(key, out edited) ? edited : fallback;
    }

    internal void Set(string key, object value)
    {
        if (values.TryGetValue(key, out object prior) && Same(prior, value)) pending.Remove(key);
        else pending[key] = value;
    }

    internal bool IsChanged(string key) { return pending.ContainsKey(key); }
    internal void Undo(string key) { pending.Remove(key); }

    internal IEnumerable<string> Changes()
    {
        foreach (var change in pending)
            yield return change.Key + Environment.NewLine + "    " + Summary(values, change.Key) + "  →  " + Json(change.Value);
    }

    private static string Summary(Dictionary<string, object> data, string key)
    {
        return data.TryGetValue(key, out object value) ? Json(value) : "(по умолчанию)";
    }

    internal IEnumerable<string> CompareBackup(WebUiCustomizationFile backup)
    {
        if (LoadError != null) yield return "Текущий файл повреждён. Ниже значения из резервной копии.";
        foreach (string key in values.Keys.Union(backup.values.Keys).OrderBy(key => key, StringComparer.Ordinal))
        {
            string before = Summary(values, key), after = Summary(backup.values, key);
            if (before != after) yield return key + Environment.NewLine + "    " + before + "  →  " + after;
        }
    }

    internal void Restore(WebUiCustomizationFile backup)
    {
        if (!backup.Exists || !string.Equals(backup.Path, BackupPath, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Резервная копия файла не найдена.");
        if (backup.LoadError != null) throw new InvalidDataException("Резервную копию не удалось прочитать. " + backup.LoadError);
        AtomicFile.Write(Path, backup.original, () => { VerifyUnchanged(); backup.VerifyUnchanged(); }, Exists ? BackupPath : null);
        original = backup.original;
        LoadError = null;
        values.Clear();
        foreach (var item in backup.values) values.Add(item.Key, item.Value);
        pending.Clear();
    }

    internal void VerifyUnchanged()
    {
        byte[] current = ReadBytes(Path);
        if (original == null ? current != null : current == null || !original.SequenceEqual(current))
            throw new IOException("Файл «" + System.IO.Path.GetFileName(Path) + "» изменился после загрузки. Перечитайте его перед сохранением.");
        if (!Directory.Exists(System.IO.Path.GetDirectoryName(Path)))
            throw new DirectoryNotFoundException("Папка файла «" + System.IO.Path.GetFileName(Path) + "» не найдена.");
    }

    internal void Save()
    {
        if (!HasChanges) return;
        var merged = new Dictionary<string, object>(values, StringComparer.Ordinal);
        foreach (var change in pending) merged[change.Key] = change.Value;
        var serializer = Serializer();
        string json = "{\n" + string.Join(",\n", merged.Select(item =>
            "    " + serializer.Serialize(item.Key) + ": " + serializer.Serialize(item.Value))) + "\n}\n";
        byte[] content = Utf8.GetBytes(json);
        AtomicFile.Write(Path, content, VerifyUnchanged, Exists ? BackupPath : null);
        original = content;
        foreach (var change in pending) values[change.Key] = change.Value;
        pending.Clear();
    }
}

internal sealed class CustomizationEntry
{
    internal string Key, Label, Hint, Category;
    internal string[] Choices;
    internal object Fallback;
    internal int Section;
    internal WebUiCustomizationFile File;
    internal readonly List<string> Fields = new List<string>();
    internal bool IsAppearance { get { return Section == 3; } }
    internal bool IsTheme { get { return IsAppearance && Key == "gradio_theme"; } }
    internal string Name { get { return Key.Substring(Key.LastIndexOf('/') + 1); } }
    internal string ValueField { get { return Fields.Contains("selected") ? "selected" : "value"; } }
    internal IEnumerable<string> ChangedFields { get { return Fields.Where(name => File.IsChanged(FieldKey(name))); } }
    internal bool NumericValue { get { return !IsAppearance && Fields.Contains("value") && WebUiCustomizationFile.IsNumber(Value(File, "value")); } }
    internal string Description
    {
        get
        {
            if (Hint != null) return Hint;
            if (Fields.Contains("selected")) return "Определяет, какая вкладка выбрана при открытии этого блока WebUI.";
            if (!Fields.Contains("value")) return "Управляет видимостью элемента в интерфейсе WebUI.";
            if (NumericValue) return "Задаёт начальное числовое значение элемента. Доступный диапазон и шаг можно изменить отдельно.";
            if (Value(File, "value") is bool) return "Задаёт начальное состояние переключателя при открытии WebUI.";
            return "Задаёт начальное значение элемента в интерфейсе WebUI.";
        }
    }

    internal string FieldKey(string field) { return IsAppearance ? Key : Key + "/" + field; }
    internal object Value(WebUiCustomizationFile file, string field)
    {
        return file.Get(FieldKey(field), IsAppearance ? Fallback : null);
    }

    internal void Validate(IDictionary<string, object> changes)
    {
        if (!changes.Keys.Any(field => field == "value" || field == "minimum" || field == "maximum" || field == "step")) return;
        decimal? min = Number(changes, "minimum"), max = Number(changes, "maximum"), step = Number(changes, "step");
        decimal? value = Number(changes, "value");
        if (min > max) throw new FormatException("Минимум должен быть меньше максимума или равен ему.");
        if (step <= 0) throw new FormatException("Шаг должен быть больше нуля.");
        if (value < min || value > max) throw new FormatException("Значение должно быть в пределах заданного диапазона.");
        if (!changes.TryGetValue("value", out object edited)) return;
        if (IsTheme && string.IsNullOrWhiteSpace(edited as string))
            throw new FormatException("Введите имя темы или Default.");
        if (Key == "extra_options_cols" && (!value.HasValue || value < 1 || value > 20 || value.Value % 1 != 0))
            throw new FormatException("Укажите целое число столбцов от 1 до 20.");
        if ((Name == "Width" || Name == "Height") && value.HasValue && (value <= 0 || value % 8 != 0))
            throw new FormatException("Ширина и высота должны быть положительными и кратными 8.");
        if ((Name == "Sampling steps" || Name == "Batch count" || Name == "Batch size") && value.HasValue && (value <= 0 || value % 1 != 0))
            throw new FormatException("Введите положительное целое число.");
        if (Name == "Seed")
        {
            decimal seed = value ?? WebUiCustomization.ReadNumber(Convert.ToString(edited, CultureInfo.InvariantCulture), "Seed");
            if (seed < -1 || seed > ulong.MaxValue || seed % 1 != 0)
                throw new FormatException("Укажите целое неотрицательное число или -1 для случайного Seed.");
        }
    }

    private decimal? Number(IDictionary<string, object> changes, string key)
    {
        if (!Fields.Contains(key)) return null;
        object value = changes.TryGetValue(key, out object edited) ? edited : Value(File, key);
        return WebUiCustomizationFile.IsNumber(value)
            ? WebUiCustomization.ReadNumber(WebUiCustomizationFile.Json(value), Label) : (decimal?)null;
    }
}

internal static class WebUiCustomization
{
    private static readonly string[] UiFields = { "value", "selected", "visible", "minimum", "maximum", "step" };
    private static readonly HashSet<string> CommonUiItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Width", "Height", "Sampling steps", "Sampling method", "Sampler", "Schedule type", "CFG Scale", "Seed", "Prompt",
        "Negative prompt", "Denoising strength", "Batch count", "Batch size", "Hires. fix", "Upscaler", "Styles"
    };
    private static readonly string[] SectionIds = { "prompt", "image", "inpaint", "sampler", "accordions", "checkboxes", "dimensions",
        "cfg", "denoising", "seed", "batch", "override_settings", "scripts" };
    private static readonly string[] CommonSettings = { "sd_model_checkpoint", "sd_vae", "live_previews_enable", "CLIP_stop_at_last_layers",
        "face_restoration", "tiling", "eta_noise_seed_delta" };
    private static readonly string[] GradioThemes =
    {
        "Default", "gradio/base", "gradio/glass", "gradio/monochrome", "gradio/seafoam", "gradio/soft", "gradio/dracula_test",
        "abidlabs/dracula_test", "abidlabs/Lime", "abidlabs/pakistan", "Ama434/neutral-barlow", "dawood/microsoft_windows",
        "finlaymacklon/smooth_slate", "Franklisi/darkmode", "freddyaboulton/dracula_revamped", "freddyaboulton/test-blue",
        "gstaff/xkcd", "Insuz/Mocha", "Insuz/SimpleIndigo", "JohnSmith9982/small_and_pretty", "nota-ai/theme", "nuttea/Softblue",
        "ParityError/Anime", "reilnuud/polite", "remilia/Ghostly", "rottenlittlecreature/Moon_Goblin", "step-3-profit/Midnight-Deep",
        "Taithrah/Minimal", "ysharma/huggingface", "ysharma/steampunk", "NoCrypt/miku"
    };
    private static readonly Dictionary<string, string> UiDescriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "Prompt", "Описание того, что модель должна изобразить." },
        { "Negative prompt", "Описание объектов и особенностей, которые следует исключить из изображения." },
        { "Styles", "Сохранённые шаблоны, добавляющие текст к промпту и негативному промпту." },
        { "Width", "Ширина изображения в пикселях. Укажите положительное число, кратное 8." },
        { "Height", "Высота изображения в пикселях. Укажите положительное число, кратное 8." },
        { "Sampling steps", "Количество шагов, за которые модель убирает шум и уточняет изображение." },
        { "Sampling method", "Алгоритм, который модель использует для удаления шума при генерации." },
        { "Sampler", "Алгоритм, который модель использует для удаления шума при генерации." },
        { "Schedule type", "Определяет, как уровень шума меняется от шага к шагу." },
        { "CFG Scale", "Определяет, насколько сильно промпт направляет генерацию." },
        { "Seed", "Задаёт начальный шум для генерации. Значение −1 выбирает случайный seed." },
        { "Variation seed", "Задаёт второй seed, который смешивается с основным для получения вариаций." },
        { "Variation strength", "Определяет, насколько сильно второй seed влияет на результат." },
        { "Denoising strength", "Определяет, насколько сильно генерация изменяет исходное изображение." },
        { "Batch count", "Количество последовательных серий генерации." },
        { "Batch size", "Количество изображений, которые генерируются одновременно в одной серии." },
        { "Hires. fix", "Добавляет второй проход для увеличения и уточнения изображения." },
        { "Upscaler", "Выбирает алгоритм увеличения изображения." },
        { "Hires steps", "Число шагов на втором проходе Hires. fix. При 0 используются шаги первого прохода." },
        { "Upscale by", "Во сколько раз увеличить исходные ширину и высоту." },
        { "Resize width to", "Целевая ширина в пикселях при увеличении через Hires. fix." },
        { "Resize height to", "Целевая высота в пикселях при увеличении через Hires. fix." },
        { "Resize mode", "Определяет, как WebUI подгоняет исходное изображение под заданные размеры." },
        { "Mask blur", "Радиус размытия границы маски. Смягчает переход между обработанной областью и исходным изображением." },
        { "Mask mode", "Выбирает, какую область обрабатывать. Внутри маски или за её пределами." },
        { "Inpaint area", "Определяет, будет ли WebUI обрабатывать всё изображение или только область маски." },
        { "Restore faces", "Добавляет обработку лиц после генерации, если доступна модель восстановления." },
        { "Tiling", "Помогает создать изображение для бесшовного повторения." },
        { "Script", "Выбирает дополнительный сценарий генерации для текущей вкладки." }
    };
    internal static readonly string[] SectionNames = { "txt2img", "img2img", "Другие элементы", "Внешний вид" };

    internal static decimal ReadNumber(string text, string label)
    {
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out decimal parsed) ||
            decimal.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) return parsed;
        throw new FormatException("Введите число в поле «" + label + "».");
    }

    private static string Category(string path, string name, int tab)
    {
        if (tab == 2)
        {
            string[] parts = path.Split('/');
            return parts[0] == "customscript" && parts.Length > 2 ? "Расширения · " + parts[1] : parts[0];
        }
        if (name.IndexOf("Hires", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("upscal", StringComparison.OrdinalIgnoreCase) >= 0)
            return "Увеличение и обработка";
        if (name.EndsWith("prompt", StringComparison.OrdinalIgnoreCase) || name == "Styles") return "Промпты и стили";
        if (name == "Width" || name == "Height" || name.StartsWith("Resize", StringComparison.Ordinal) || name.StartsWith("Batch", StringComparison.Ordinal))
            return "Размер и серия";
        if (name.IndexOf("sampl", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("scale", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name == "Schedule type" || name == "Denoising strength") return "Сэмплирование";
        if (name.IndexOf("seed", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Variation", StringComparison.OrdinalIgnoreCase) >= 0)
            return "Seed и вариативность";
        return "Прочие параметры";
    }

    internal static IEnumerable<CustomizationEntry> Fields(WebUiCustomizationFile file, int section)
    {
        var entries = new Dictionary<string, CustomizationEntry>(StringComparer.Ordinal);
        foreach (string key in file.Keys)
        {
            int cut = key.LastIndexOf('/');
            if (cut < 1) continue;
            string field = key.Substring(cut + 1);
            if (!UiFields.Contains(field)) continue;
            int tab = key.StartsWith("txt2img/", StringComparison.Ordinal) ? 0 : key.StartsWith("img2img/", StringComparison.Ordinal) ? 1 : 2;
            if (section != tab) continue;
            string path = key.Substring(0, cut);
            if (!entries.TryGetValue(path, out CustomizationEntry entry))
            {
                string name = path.Substring(path.LastIndexOf('/') + 1);
                UiDescriptions.TryGetValue(name, out string hint);
                entry = new CustomizationEntry { Key = path, Label = name, Hint = hint,
                    Section = tab, Category = Category(path, name, tab), File = file };
                entries.Add(path, entry);
            }
            entry.Fields.Add(field);
        }
        return entries.Values.OrderByDescending(entry => CommonUiItems.Contains(entry.Name))
            .ThenBy(entry => entry.Label, StringComparer.CurrentCultureIgnoreCase);
    }

    internal static IEnumerable<CustomizationEntry> Appearance(WebUiCustomizationFile file)
    {
        string[] settings = CommonSettings.Concat(file.Keys).Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal).ToArray();
        yield return AppearanceField(file, "Тема", "gradio_theme", "Gradio theme", "Задаёт оформление WebUI. Выберите тему из списка или укажите свою через «Изменить…».", "Default", GradioThemes);
        yield return AppearanceField(file, "Тема", "gradio_themes_cache", "Cache gradio themes locally", "Хранит загруженные темы Gradio локально для повторного использования.", true);
        yield return AppearanceField(file, "Расположение", "quicksettings_list", "Quicksettings list", "Эти настройки появятся вверху страницы. По одному имени на строку.",
            new[] { "sd_model_checkpoint" }, settings);
        yield return AppearanceField(file, "Расположение", "ui_reorder_list", "UI item order for txt2img/img2img tabs", "Указанные блоки идут первыми. Порядок задаётся строками сверху вниз.",
            new string[0], SectionIds);
        yield return AppearanceField(file, "Дополнительные настройки", "extra_options_txt2img", "Settings for txt2img", "Выбирает дополнительные настройки для вкладки txt2img. Требуется встроенное расширение extra-options-section.",
            new string[0], settings);
        yield return AppearanceField(file, "Дополнительные настройки", "extra_options_img2img", "Settings for img2img", "Выбирает дополнительные настройки для вкладки img2img. Требуется встроенное расширение extra-options-section.",
            new string[0], settings);
        yield return AppearanceField(file, "Дополнительные настройки", "extra_options_cols", "Number of columns for added settings", "Количество столбцов в блоке дополнительных настроек, от 1 до 20.", 1);
        yield return AppearanceField(file, "Дополнительные настройки", "extra_options_accordion", "Place added settings into an accordion", "Помещает дополнительные настройки в сворачиваемый блок.", false);
    }

    private static CustomizationEntry AppearanceField(WebUiCustomizationFile file, string category, string key, string label, string hint,
        object fallback, string[] choices = null)
    {
        var entry = new CustomizationEntry { Key = key, Label = label, Hint = hint, Fallback = fallback, Choices = choices,
            File = file, Category = category, Section = 3 };
        entry.Fields.Add("value");
        return entry;
    }
}
