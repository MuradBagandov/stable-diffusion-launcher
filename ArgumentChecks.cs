using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;

internal enum ArgumentSeverity { Error, Warning, Note }

internal sealed class ArgumentFinding
{
    public ArgumentSeverity Severity { get; set; }
    public string Message { get; set; }
}

internal static class ArgumentChecks
{
    private static readonly Lazy<List<ArgumentOption>> Catalog = new Lazy<List<ArgumentOption>>(ArgumentOption.ReadCatalog);
    private static readonly string[] AttentionOptions = { "--xformers", "--opt-sdp-attention", "--opt-sdp-no-mem-attention",
        "--opt-split-attention", "--opt-split-attention-v1", "--opt-split-attention-invokeai", "--opt-sub-quad-attention" };

    internal static List<ArgumentFinding> Check(string arguments, BatchFile batch)
    {
        var issues = new List<ArgumentFinding>();
        Action<ArgumentSeverity, string> report = (severity, message) => issues.Add(new ArgumentFinding { Severity = severity, Message = message });
        List<ArgumentToken> tokens;
        try { tokens = ArgumentText.Parse(arguments); }
        catch (FormatException exception) { report(ArgumentSeverity.Error, exception.Message); return issues; }

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ArgumentOption option in Catalog.Value)
        {
            List<OptionOccurrence> matches = ArgumentText.Find(tokens, option);
            if (matches.Count == 0) continue;
            if (matches.Count > 1 && !option.IsRepeated) report(ArgumentSeverity.Warning, option.Name + " указан несколько раз.");
            foreach (OptionOccurrence occurrence in matches)
            {
                if (option.IsFlag && tokens[occurrence.Index].Value.Contains("="))
                    report(ArgumentSeverity.Error, option.Name + " указывается без значения.");
                else if (option.IsFlag) options[option.Name] = null;
                else if (occurrence.Values.Count == 0 || occurrence.Values.Any(value => value.Length == 0))
                    report(ArgumentSeverity.Error, "Укажите значение для " + option.Name + ".");
                else if (option.Kind == 'n' && (!int.TryParse(occurrence.Values[0], NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int number) || option.Name == "--port" && (number < 1 || number > 65535)))
                    report(ArgumentSeverity.Error, option.Name == "--port" ? "Для --port укажите число от 1 до 65535." : option.Name + " требует целого числа.");
                else if (option.Name == "--precision" && !option.Choices.Contains(occurrence.Values[0], StringComparer.Ordinal))
                    report(ArgumentSeverity.Error, "Для --precision выберите autocast, full или half.");
                else options[option.Name] = occurrence.Values[0];
            }
            if (option.Group == "Устаревшие" && options.ContainsKey(option.Name))
                report(ArgumentSeverity.Note, option.Name + " — устаревший параметр. В актуальном AUTOMATIC1111 он не влияет на работу.");
        }

        Func<string, bool> has = options.ContainsKey;
        bool lowVram = has("--lowvram"), medVram = has("--medvram"), medVramSdxl = has("--medvram-sdxl");
        var settings = batch != null && (lowVram || medVram || medVramSdxl || AttentionOptions.Any(has) ||
            has("--force-enable-xformers") || has("--disable-opt-split-attention")) ? ReadSettings(batch, arguments) : null;
        CheckAttention(has, settings, report);
        CheckMemory(settings, lowVram, medVram, medVramSdxl, report);
        options.TryGetValue("--precision", out string precision);
        CheckPrecision(has, precision, report);
        CheckAccess(options, report);
        CheckStartup(has, batch, report);

        return issues.GroupBy(issue => issue.Message, StringComparer.Ordinal).Select(group => group.First())
            .OrderBy(issue => issue.Severity).ToList();
    }

    private static void CheckAttention(Func<string, bool> has, Dictionary<string, object> settings, Action<ArgumentSeverity, string> report)
    {
        bool xformers = has("--xformers"), forced = has("--force-enable-xformers");
        var methods = AttentionOptions.Where(has).ToList();
        if (forced && !xformers) methods.Insert(0, "--force-enable-xformers");
        if (methods.Count > 1)
            report(ArgumentSeverity.Warning, "Указано несколько методов cross-attention — " + string.Join(", ", methods) +
                ". WebUI применяет один метод. При автовыборе результат зависит от доступных реализаций и их приоритета.");
        if (methods.Count > 0 && has("--disable-opt-split-attention"))
            report(ArgumentSeverity.Warning, "--disable-opt-split-attention отключает оптимизацию cross-attention в режиме Automatic, даже если указан " +
                string.Join(", ", methods) + ".");
        if ((methods.Count > 0 || has("--disable-opt-split-attention")) &&
            Property(settings, "cross_attention_optimization") is string selection && selection.Length != 0 && selection != "Automatic")
            report(ArgumentSeverity.Note, "В настройках WebUI выбран режим cross-attention вручную. Эти флаги управляют режимом Automatic.");
        if (forced)
            report(ArgumentSeverity.Warning, xformers ? "--force-enable-xformers пропускает проверку совместимости xFormers." :
                "--force-enable-xformers пропускает проверку совместимости. Подготовка окружения устанавливает xFormers при --xformers.");
        if (has("--xformers-flash-attention"))
        {
            if (!xformers && !forced)
                report(ArgumentSeverity.Warning, "--xformers-flash-attention действует при активном xFormers. В этом запуске xFormers не включён.");
            else report(ArgumentSeverity.Note, "--xformers-flash-attention используется только для совместимых операций. Поддержка зависит от модели и сборки xFormers.");
        }
        if (has("--opt-channelslast") && methods.Count > 0)
            report(ArgumentSeverity.Note, "--opt-channelslast меняет раскладку тензоров и может работать вместе с оптимизацией внимания. Эффект на скорость стоит сравнивать в тесте профилей.");
    }

    private static void CheckMemory(Dictionary<string, object> settings,
        bool lowVram, bool medVram, bool medVramSdxl, Action<ArgumentSeverity, string> report)
    {
        if (lowVram && (medVram || medVramSdxl))
            report(ArgumentSeverity.Warning, "--lowvram имеет приоритет. Дополнительные режимы " +
                (medVram && medVramSdxl ? "--medvram и --medvram-sdxl" : medVram ? "--medvram" : "--medvram-sdxl") + " избыточны.");
        else if (medVram && medVramSdxl)
            report(ArgumentSeverity.Warning, "--medvram уже применяется к SDXL. Дополнительный --medvram-sdxl избыточен.");
        if ((lowVram || medVram || medVramSdxl) && Equals(Property(settings, "show_progress_type"), "Full") &&
            !Equals(Property(settings, "live_previews_enable"), false))
        {
            string scope = medVramSdxl && !lowVram && !medVram ? " при работе с SDXL" : "";
            report(Equals(Property(settings, "live_preview_allow_lowvram_full"), true) ? ArgumentSeverity.Warning : ArgumentSeverity.Note,
                Equals(Property(settings, "live_preview_allow_lowvram_full"), true) ?
                    "Полное живое превью Full может заметно замедлить генерацию в режиме экономии VRAM" + scope + "." :
                    "WebUI заменяет полное превью Full на Approx NN в режиме экономии VRAM" + scope + ".");
        }
    }

    private static void CheckPrecision(Func<string, bool> has, string precision, Action<ArgumentSeverity, string> report)
    {
        if (!has("--no-half")) return;
        if (precision == "half")
            report(ArgumentSeverity.Error, "--precision half и --no-half несовместимы. WebUI не загрузит модель с этой комбинацией.");
        if (precision == "full")
            report(ArgumentSeverity.Note, "--no-half уже оставляет веса модели в FP32. --precision full относится к режиму вычислений и зависит от версии WebUI.");
        if (has("--upcast-sampling"))
            report(ArgumentSeverity.Note, "--upcast-sampling не даёт дополнительного эффекта вместе с --no-half.");
        if (has("--no-half-vae"))
            report(ArgumentSeverity.Note, "С --no-half VAE уже работает без перехода на FP16. Отдельный --no-half-vae избыточен.");
        if (precision != "half")
            report(ArgumentSeverity.Note, "--no-half оставляет модель в FP32. Это может увеличить расход VRAM и снизить скорость по сравнению с FP16.");
    }

    private static void CheckAccess(Dictionary<string, string> options, Action<ArgumentSeverity, string> report)
    {
        Func<string, bool> has = options.ContainsKey;
        bool apiOnly = has("--nowebui"), api = has("--api") || apiOnly;
        bool publicGradio = has("--share") && !apiOnly;
        bool tunnel = !apiOnly && (has("--share") || has("--ngrok"));
        options.TryGetValue("--server-name", out string server);
        bool remote = tunnel || (server != null ? !Loopback(server) : has("--listen"));
        if (!apiOnly && (tunnel || has("--listen") || server != null))
        {
            if (has("--enable-insecure-extension-access"))
                report(ArgumentSeverity.Warning, "--enable-insecure-extension-access снимает ограничение управления расширениями при сетевом запуске.");
            else report(ArgumentSeverity.Note, "При сетевом запуске WebUI ограничивает управление расширениями.");
        }
        if (publicGradio && !has("--gradio-auth") && !has("--gradio-auth-path"))
            report(ArgumentSeverity.Warning, "--share создаёт публичную ссылку WebUI. Для входа в интерфейс не задана аутентификация Gradio.");
        if (api && remote && !has("--api-auth"))
            report(ArgumentSeverity.Warning, "API доступен в сетевом режиме без --api-auth. Настройки входа в Gradio относятся только к интерфейсу.");
        if (has("--api-auth") && !api)
            report(ArgumentSeverity.Warning, "Для --api-auth включите API через --api или --nowebui.");
        if (apiOnly && has("--api"))
            report(ArgumentSeverity.Note, "--nowebui уже включает API и запускает его без интерфейса. Дополнительный --api избыточен.");
        if (apiOnly && has("--share"))
            report(ArgumentSeverity.Note, "В режиме --nowebui интерфейс Gradio не запускается. Публичная ссылка --share недоступна.");
        if (has("--tls-keyfile") != has("--tls-certfile"))
            report(ArgumentSeverity.Warning, has("--tls-keyfile") ? "Для TLS вместе с --tls-keyfile укажите --tls-certfile." :
                "Для TLS вместе с --tls-certfile укажите --tls-keyfile.");
        if (has("--disable-all-extensions") && has("--disable-extra-extensions"))
            report(ArgumentSeverity.Note, "--disable-all-extensions отключает все расширения. Дополнительный --disable-extra-extensions избыточен.");
        if (has("--hide-ui-dir-config") && !apiOnly)
            report(ArgumentSeverity.Note, "--hide-ui-dir-config отключает пакетную обработку img2img из папок в интерфейсе.");
        if (has("--freeze-settings"))
            report(ArgumentSeverity.Note, "--freeze-settings ограничивает изменение и сохранение настроек через интерфейс и API WebUI.");
    }

    private static bool Loopback(string server)
    {
        return server.TrimEnd('.').Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(server.Trim('[', ']'), out IPAddress address) && IPAddress.IsLoopback(address);
    }

    private static void CheckStartup(Func<string, bool> has, BatchFile batch, Action<ArgumentSeverity, string> report)
    {
        if (has("--skip-load-model-at-start"))
            report(ArgumentSeverity.Note, "--skip-load-model-at-start откладывает загрузку модели. Первое обращение к модели может занять больше времени.");
        if (has("--reinstall-torch"))
            report(ArgumentSeverity.Note, has("--skip-prepare-environment") ?
                "Подготовка окружения пропущена через --skip-prepare-environment. --reinstall-torch не сработает." :
                "--reinstall-torch повторяет установку PyTorch при каждом запуске. Уберите его после разовой переустановки.");
        if (has("--reinstall-xformers"))
            report(ArgumentSeverity.Note, has("--skip-prepare-environment") ?
                "Подготовка окружения пропущена через --skip-prepare-environment. --reinstall-xformers не сработает." :
                !has("--xformers") ? "--reinstall-xformers срабатывает на этапе подготовки окружения с --xformers." :
                "--reinstall-xformers повторяет установку xFormers при каждом запуске. Уберите его после разовой переустановки.");
        if (has("--device-id"))
        {
            string[] variables = new[] { "CUDA_VISIBLE_DEVICES", "HIP_VISIBLE_DEVICES" }.Where(name =>
                batch != null && batch.TryGetVisibleDevices(name, out string value) ? value.Length != 0 :
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))).ToArray();
            if (variables.Length != 0)
                report(ArgumentSeverity.Warning, "--device-id указан вместе с " + string.Join(", ", variables) +
                    ". Проверьте индекс устройства после фильтрации и перенумерации видимых GPU.");
        }
    }

    private static Dictionary<string, object> ReadSettings(BatchFile batch, string arguments)
    {
        try
        {
            if (batch.EditRestriction != null) return null;
            string path = new WebUiSession(batch.Path, arguments).CustomizationPath(true);
            return File.Exists(path) ? LaunchSettings.ReadJson<Dictionary<string, object>>(path) : null;
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException ||
            exception is InvalidOperationException || exception is FormatException || exception is NotSupportedException) { return null; }
    }

    private static object Property(Dictionary<string, object> settings, string key)
    {
        return settings != null && settings.TryGetValue(key, out object value) ? value : null;
    }
}
