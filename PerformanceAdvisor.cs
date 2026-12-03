using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

internal enum AdvisorGoal { Speed, Memory, Quality, Useful, Error }
internal enum AdvisorModel { Unknown, Sd15, Sdxl }

internal sealed class PerformanceAdvisor
{
    private static readonly Lazy<Dictionary<string, ArgumentOption>> Catalog = new Lazy<Dictionary<string, ArgumentOption>>(
        () => ArgumentOption.ReadCatalog().ToDictionary(option => option.Name, StringComparer.Ordinal));
    private static readonly string[] AttentionFlags = { "--xformers", "--force-enable-xformers", "--opt-sdp-attention",
        "--opt-sdp-no-mem-attention", "--opt-split-attention", "--opt-split-attention-v1", "--opt-split-attention-invokeai",
        "--opt-sub-quad-attention", "--disable-opt-split-attention" };
    private static readonly string[] MemoryFlags = { "--lowvram", "--medvram", "--medvram-sdxl" };

    private readonly List<ArgumentToken> tokens;
    private readonly WebUiCustomizationFile defaults, settings;
    private readonly List<ArgumentFinding> findings;
    private readonly Dictionary<string, string> drafts = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly Dictionary<string, string> draftNotices = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly string parseError, editRestriction;

    internal PerformanceAdvisor(string arguments, BatchFile batch)
    {
        findings = ArgumentChecks.Check(arguments, batch);
        editRestriction = batch == null ? "Выберите папку с webui-user.bat, чтобы добавить совет в черновик." : batch.EditRestriction;
        try { tokens = ArgumentText.Parse(arguments); }
        catch (FormatException exception) { parseError = exception.Message; return; }
        if (editRestriction != null) return;
        var webUi = new WebUiSession(batch.Path, arguments);
        defaults = ReadConfig(webUi, false);
        settings = ReadConfig(webUi, true);
        foreach (string flag in MemoryFlags.Concat(new[] { "--opt-sdp-attention", "--no-half-vae", "--api" })) CheckDraft(flag, batch);
    }

    internal string Recommend(AdvisorGpu gpu, double ramGiB, AdvisorGoal goal, AdvisorModel model, AdvisorSession session,
        string error, out string proposedFlag, out string actionHint)
    {
        proposedFlag = null;
        var advice = new List<string>();
        if (goal == AdvisorGoal.Error) AddError(advice, session, error, UsesCpu(session) || CpuInDraft(), model, out proposedFlag);
        if (session != null) advice.Add(SessionSummary(session, gpu));
        string checkpoint = session?.Checkpoint ?? Values("--ckpt").LastOrDefault() ?? settings?.Get("sd_model_checkpoint") as string;
        if (!string.IsNullOrWhiteSpace(checkpoint) && (session == null || session.MatchesDraft || session.Checkpoint != null))
            advice.Add((session?.Checkpoint == null ? "Модель по настройкам черновика · " : "Модель по API сеанса · ") + checkpoint);
        string currentDefaults = string.Join(" · ", new[] { Default("Width", "Ширина"), Default("Height", "Высота"),
            Default("Sampling steps", "Шаги"), Default("CFG Scale", "CFG"), Default("Batch size", "Batch size") }.Where(value => value != null));
        if (currentDefaults.Length != 0 && goal != AdvisorGoal.Useful && (session == null || session.MatchesDraft))
            advice.Add("Значения txt2img из файла по аргументам черновика\n" + currentDefaults);

        bool cpu = CpuInDraft() || UsesCpu(session);
        bool nvidia = gpu?.Vendor == 0x10de && !cpu && !new[] { "--use-ipex", "--use-directml", "--directml" }
            .Any(name => Has(name) || Has(name, session?.Arguments));
        switch (goal)
        {
            case AdvisorGoal.Speed:
                AddSpeed(advice, gpu, nvidia, cpu, model, session, out proposedFlag);
                break;
            case AdvisorGoal.Memory:
                AddMemory(advice, gpu, nvidia, cpu, model, ramGiB, session, out proposedFlag);
                break;
            case AdvisorGoal.Quality:
                AddQuality(advice, model, session);
                break;
            case AdvisorGoal.Useful:
                AddUseful(advice);
                if (!Has("--nowebui") && !new[] { "--listen", "--share", "--ngrok", "--server-name" }.Any(Has)) proposedFlag = "--api";
                break;
        }

        actionHint = "Совет для ручной настройки";
        if (proposedFlag != null)
        {
            if (session?.MatchesDraft == false)
            {
                advice.Add("Чтобы перенести совет, выберите папку этого сеанса во вкладке «Параметры».");
                actionHint = "Другая установка";
                proposedFlag = null;
            }
            else if (Has(proposedFlag))
            {
                advice.Add(proposedFlag + " уже есть в черновике. Для применения сохраните параметры и запустите сеанс с аргументами из BAT.");
                actionHint = "Аргумент уже в черновике";
                proposedFlag = null;
            }
            else if (DraftWithFlag(proposedFlag) == null)
            {
                draftNotices.TryGetValue(proposedFlag, out string reason);
                advice.Add(parseError ?? editRestriction ?? reason ?? "Откройте «Проверить аргументы…», чтобы уточнить сочетание параметров.");
                actionHint = "Требуется правка черновика";
                proposedFlag = null;
            }
            else
            {
                if (draftNotices.TryGetValue(proposedFlag, out string notice))
                    advice.Insert(goal == AdvisorGoal.Error ? 1 : 0, "Предлагаемая правка черновика\n" + notice);
                actionHint = "Для выбранной папки · требуется сохранение BAT";
            }
        }
        if (parseError != null && actionHint == "Совет для ручной настройки") advice.Add("Черновик BAT · " + parseError);
        else if (findings.Count > 0)
            advice.Add("Проверка текущих аргументов · " + findings.Count + " замечаний. Подробности в «Проверить аргументы…».");
        return string.Join("\n\n", advice);
    }

    internal string DraftWithFlag(string flag)
    {
        return drafts.TryGetValue(flag, out string draft) ? draft : null;
    }

    private void CheckDraft(string flag, BatchFile batch)
    {
        if (Has(flag)) return;
        List<ArgumentToken> updated = tokens;
        string[] replaced = MemoryFlags.Contains(flag) ? MemoryFlags.Where(Has).ToArray() : Array.Empty<string>();
        foreach (string removal in replaced) updated = ArgumentText.Parse(ArgumentText.Update(updated, Catalog.Value[removal], null));
        string draft = ArgumentText.Update(updated, Catalog.Value[flag], Array.Empty<string>());
        var newFindings = ArgumentChecks.Check(draft, batch).Where(item => !findings.Any(prior =>
            prior.Severity == item.Severity && prior.Message == item.Message)).ToArray();
        if (!newFindings.Any(item => item.Severity == ArgumentSeverity.Error)) drafts[flag] = draft;
        var changes = new List<string>();
        if (replaced.Length > 0) changes.Add("В черновике " + flag + " заменит " + string.Join(", ", replaced) + ".");
        changes.AddRange(newFindings.Where(item => item.Severity != ArgumentSeverity.Note).Select(item => item.Message));
        if (changes.Count > 0) draftNotices[flag] = string.Join("\n", changes);
    }

    private void AddSpeed(List<string> advice, AdvisorGpu gpu, bool nvidia, bool cpu, AdvisorModel model, AdvisorSession session, out string flag)
    {
        flag = null;
        string optimization = session?.AttentionSetting ?? settings?.Get("cross_attention_optimization") as string;
        string attention = string.Join(", ", AttentionFlags.Where(Has));
        if (attention.Length != 0) advice.Add("Настройка внимания уже задана в черновике\n" + attention + ". Сравнивайте методы по одному в тесте профилей.");
        else if (optimization != null && optimization != "Automatic")
            advice.Add("WebUI использует «" + optimization + "» для cross-attention. Для проверки флагов внимания выберите Automatic в настройках WebUI.");
        else if (string.Equals(session?.Attention, "sdp", StringComparison.OrdinalIgnoreCase))
            advice.Add("В сеансе уже применяется SDP. Проверьте скорость на своей задаче в тесте профилей.");
        else if (session?.Torch != null && int.TryParse(session.Torch.Split('.')[0], out int major) && major < 2)
            advice.Add("В журнале сеанса указан PyTorch " + session.Torch + ". Для --opt-sdp-attention требуется PyTorch 2.");
        else if (nvidia)
        {
            advice.Add("Попробуйте --opt-sdp-attention\nПодходит для CUDA-сборки с PyTorch 2 и режимом Automatic. Сравните с текущим запуском на одном seed. Если Torch или backend неизвестны, сначала проверьте журнал запуска.");
            flag = "--opt-sdp-attention";
        }
        else if (cpu) advice.Add("Генерация настроена на ЦП через --use-cpu. Ускорение через CUDA требует совместимой видеокарты и сборки PyTorch.");
        else if (gpu != null) advice.Add("Для " + gpu.Name + " выбор оптимизаций зависит от backend вашей сборки. Сравните Automatic и доступные методы в разделе Optimizations WebUI.");
        else advice.Add("Выберите используемую видеокарту для совета по оптимизации внимания.");

        if (Has("--lowvram") || Has("--medvram") || Has("--medvram-sdxl"))
            advice.Add("Включён режим экономии VRAM. Сравните пиковый расход во вкладке «Сеансы» с объёмом VRAM видеокарты. Если памяти хватает, протестируйте профиль без этого режима. Перенос частей модели между ЦП и GPU может замедлять генерацию.");
        if (Has("--no-half") || Values("--precision").LastOrDefault() == "full")
            advice.Add("Проверьте, нужна ли полная точность. FP32 часто требует больше VRAM. Перед сменой точности учтите, для каких моделей она понадобилась.");
        advice.Add("Настройки генерации\nОтключите Hires. fix и Full live preview на пробных запусках. Для " +
            (model == AdvisorModel.Unknown ? "выбранной модели начните с рекомендованного числа шагов" : "обычного чекпойнта начните с 20–30 шагов") +
            ". В тесте профилей сравнивайте одну модель, seed, разрешение и число шагов.");
    }

    private void AddMemory(List<string> advice, AdvisorGpu gpu, bool nvidia, bool cpu, AdvisorModel model, double ramGiB,
        AdvisorSession session, out string flag)
    {
        flag = null;
        string current = MemoryFlags.FirstOrDefault(Has);
        string applied = MemoryFlags.FirstOrDefault(name => Has(name, session?.Arguments));
        if (cpu) advice.Add("Включён запуск модели на ЦП. Основной лимит для этого режима — оперативная память.");
        else if (current != null) advice.Add("В черновике уже есть " + current + ". " +
            (current == "--medvram-sdxl" ? "Действует только на SDXL. " : "") +
            "Если памяти всё равно не хватает, уменьшите разрешение или отключите второй проход. --lowvram переносит больше частей модели и обычно медленнее.");
        else if (applied != null)
        {
            advice.Add("Сеанс запущен с " + applied + ". Сравните его пиковую VRAM с объёмом видеокарты. Этот же режим можно перенести в черновик BAT.");
            flag = applied;
        }
        else if (gpu == null || gpu.MemoryGiB < 1)
            advice.Add("Объём выделенной VRAM неизвестен. Проверьте пиковый расход во вкладке «Сеансы» на своей модели.");
        else
        {
            // ponytail: VRAM thresholds are starting points. Peak usage on the user's actual model and resolution takes precedence.
            bool measuredPressure = gpu.AdapterId.HasValue && gpu.AdapterId == session?.Resources?.GpuAdapterId &&
                session.PeakVram >= .9 * gpu.MemoryGiB * 1073741824d;
            bool tight = measuredPressure || (model == AdvisorModel.Sdxl ? gpu.MemoryGiB < 10 : model == AdvisorModel.Sd15 && gpu.MemoryGiB < 6);
            string memoryFlag = model == AdvisorModel.Sdxl ? "--medvram-sdxl" : "--medvram";
            if (tight)
            {
                advice.Add("Попробуйте " + memoryFlag + " при нехватке VRAM\nРежим экономит память видеокарты ценой скорости. " +
                    (model == AdvisorModel.Sdxl ? "Действует для SDXL." : "Начните с разрешения, рекомендованного для модели.") +
                    (nvidia ? "" : " Проверьте поддержку этого режима в вашей сборке."));
                if (nvidia) flag = memoryFlag;
            }
            else if (model == AdvisorModel.Unknown)
                advice.Add("Уточните семейство модели. При ошибке CUDA out of memory для SDXL можно начать с --medvram-sdxl, для SD 1.5 — с --medvram.");
            else advice.Add("Для этой модели начните с обычного запуска. Если VRAM заканчивается на вашем разрешении, проверьте " + memoryFlag + ".");
        }
        if (ramGiB > 0 && ramGiB <= 16)
            advice.Add("ОЗУ " + ramGiB.ToString("0.#") + " ГБ. При переносе весов в ОЗУ следите и за системной памятью. Несколько сеансов могут исчерпать её быстрее.");
        advice.Add("Настройки генерации\nBatch size = 1. Для нескольких изображений увеличьте Batch count. Уменьшите разрешение или масштаб Hires. fix. Проверьте пик VRAM во вкладке «Сеансы».");
    }

    private void AddQuality(List<string> advice, AdvisorModel model, AdvisorSession session)
    {
        string resolution = model == AdvisorModel.Sd15 ? "512 × 512 — отправная точка для SD 1.5" :
            model == AdvisorModel.Sdxl ? "1024 × 1024 — отправная точка для SDXL" : "Выберите разрешение из рекомендаций к чекпойнту";
        advice.Add(resolution + ". Сравнивайте Sampling method, Schedule type и Sampling steps на одном seed и промпте. Для ускоренных моделей выбирайте число шагов и CFG Scale по описанию модели.");
        if (model != AdvisorModel.Unknown)
            advice.Add("Для обычного чекпойнта можно сравнить DPM++ 2M с Karras и пресет модели на 20–30 шагах. Меняйте один параметр за раз.");
        advice.Add("Для дополнительной детализации попробуйте Hires. fix на готовом удачном кадре. Второй проход требует больше времени и VRAM. Высокое Denoising strength сильнее меняет детали и композицию.");
        if (Has("--no-half-vae", session?.Arguments) || Has("--no-half", session?.Arguments))
            advice.Add("В сеансе уже задана FP32 для VAE. Если ошибка NaN повторяется, проверьте совместимость VAE с чекпойнтом.");
        else advice.Add(Has("--no-half-vae") || Has("--no-half") ? "VAE в FP32 задана в черновике. Эту настройку обычно используют при NaN или чёрных изображениях из-за VAE." :
            "При NaN или чёрных изображениях из-за VAE попробуйте --no-half-vae. Это способ устранить проблему с точностью VAE, с дополнительным расходом VRAM.");
    }

    private void AddUseful(List<string> advice)
    {
        advice.Add("--api\n" + (Has("--api") || Has("--nowebui") ? "API уже включён аргументами." :
            "Включает API для отмены генерации и чтения прогресса из лаунчера. Для сетевого доступа проверьте адрес и аутентификацию."));
        advice.Add("--ckpt-dir и --vae-dir\nПомогают вынести модели и VAE в общие папки для нескольких установок.");
        advice.Add("--port\nПозволяет задать предпочитаемый порт. Лаунчер подбирает свободный порт, если он занят.");
        advice.Add("--skip-load-model-at-start\nОткладывает загрузку модели. Первый запрос генерации займёт больше времени.");
        advice.Add("Параметры WebUI\nВ «Кастомизации» задайте свои значения Width, Height, Sampling steps и Batch size. Для оформления доступны Gradio theme и Quicksettings list.");
    }

    private void AddError(List<string> advice, AdvisorSession session, string error, bool cpu, AdvisorModel model, out string flag)
    {
        flag = null;
        if (string.IsNullOrWhiteSpace(error))
        {
            advice.Add(session == null ? "Выберите сеанс, чтобы разобрать его журнал." : "В сохранённых строках журнала этого сеанса пока нет ошибок.");
            return;
        }
        var issue = LaunchDiagnostics.Classify(error);
        advice.Add((LaunchDiagnostics.Describe(issue) ?? "Эту ошибку советчик ещё не распознаёт.") + "\n" + ShortError(error));
        switch (issue)
        {
            case LaunchIssue.Vram:
                advice.Add("Начните с Batch size = 1 и выключите Hires. fix для проверки. Если ошибка повторится, уменьшите разрешение. При нескольких сеансах проверьте, сколько VRAM занимают остальные процессы.");
                string current = MemoryFlags.FirstOrDefault(name => Has(name, session?.Arguments ?? tokens));
                if (cpu || current == "--lowvram") break;
                bool alreadySaving = current == "--medvram" || current == "--medvram-sdxl" && model == AdvisorModel.Sdxl;
                flag = alreadySaving ? "--lowvram" : model == AdvisorModel.Sdxl ? "--medvram-sdxl" : "--medvram";
                if (current == "--medvram-sdxl" && model == AdvisorModel.Unknown)
                {
                    advice.Add("Уточните семейство модели. --medvram-sdxl действует только для SDXL.");
                    flag = null;
                }
                if (Has("--lowvram")) flag = "--lowvram";
                if (flag != null) advice.Add("Если уменьшения нагрузки недостаточно, попробуйте " + flag + ". Экономия VRAM обычно снижает скорость.");
                break;
            case LaunchIssue.Vae:
                if (Has("--no-half", session?.Arguments) || Has("--no-half-vae", session?.Arguments) || Has("--no-half"))
                    advice.Add("Для VAE уже задана полная точность. Проверьте другой совместимый VAE или выберите Automatic в настройках модели и повторите генерацию.");
                else
                {
                    flag = "--no-half-vae";
                    advice.Add("Попробуйте --no-half-vae для вычислений VAE в FP32. Это увеличит расход VRAM. Если ошибка сохранится, проверьте совместимость файла VAE с чекпойнтом.");
                }
                break;
            case LaunchIssue.Unet:
                advice.Add("В Settings → Stable Diffusion проверьте Upcast cross attention layer to float32. Повторите тест на том же seed. При повторении проверьте чекпойнт и метод внимания.");
                break;
            case LaunchIssue.Ram:
                advice.Add("Закройте лишние сеансы, уменьшите Batch size и проверьте, хватает ли места для файла подкачки Windows. Режимы экономии VRAM могут переносить часть нагрузки в ОЗУ.");
                break;
            case LaunchIssue.Gpu:
                advice.Add("Сверьте драйвер, CUDA или другой backend и сборку PyTorch именно в папке этого сеанса. Для начала используйте «Проверить установку…» и первые строки журнала.");
                break;
            case LaunchIssue.Xformers:
                advice.Add("Проверьте совместимость xFormers с PyTorch и драйвером. Для сравнения запустите профиль без флагов xFormers и с Automatic в Optimizations.");
                break;
            case LaunchIssue.Disk:
                advice.Add("Проверьте свободное место на диске модели, на диске установки и в системной папке временных файлов.");
                break;
            case LaunchIssue.Port:
                advice.Add("Посмотрите адреса во вкладке «Сеансы». Для нового запуска укажите свободный --port или оставьте автоматический выбор лаунчеру.");
                break;
            case LaunchIssue.Python:
                advice.Add("Проверьте установку через «Проверить установку…». Сверьте путь PYTHON в webui-user.bat и путь, указанный в сообщении журнала.");
                break;
            case LaunchIssue.Permission:
                advice.Add("Проверьте права текущей учётной записи по пути из журнала. Если путь указывает на выходную папку, выберите доступную для записи папку в WebUI.");
                break;
            case LaunchIssue.Model:
                advice.Add("Проверьте, завершилась ли загрузка файла. Для диагностики попробуйте заведомо исправный чекпойнт. Затем при необходимости скачайте повреждённый файл заново.");
                break;
            default:
                advice.Add("Откройте журнал сеанса и посмотрите первые строки traceback перед этим сообщением. Если сбой начался после изменения аргументов, сравните текущий запуск с последним успешным через меню «Сеанс».");
                break;
        }
    }

    internal static string ShortError(string error, int maxLength = 400)
    {
        string line = (error ?? "").Split('\n', '\r')[0].Trim();
        return line.Length > maxLength ? line.Substring(0, maxLength - 1) + "…" : line;
    }

    private string SessionSummary(AdvisorSession session, AdvisorGpu gpu)
    {
        var lines = new List<string> { session.Caption + " · " + session.Status };
        var versions = new[] { session.Version == null ? null : "WebUI " + session.Version,
            session.Torch == null ? null : "PyTorch " + session.Torch, "Профиль · " + (session.Session.Profile ?? "из BAT") };
        lines.Add(string.Join(" · ", versions.Where(value => value != null)));
        if (!session.MatchesDraft) lines.Add("Папка сеанса · " + Path.GetDirectoryName(session.Session.BatchPath));
        if (session.Device != null) lines.Add("Устройство из журнала · " + session.Device);
        if (gpu?.AdapterId is ulong id && session.Resources?.GpuAdapterId == id) lines.Add("GPU сеанса по счётчикам · " + gpu.Name);
        if (session.Attention != null) lines.Add("Оптимизация внимания из журнала · " + session.Attention);
        if (session.AttentionSetting != null) lines.Add("Настройка cross-attention по API · " + session.AttentionSetting);
        string[] activeFlags = AttentionFlags.Concat(MemoryFlags).Concat(new[] { "--no-half", "--no-half-vae", "--upcast-sampling", "--use-cpu", "--use-ipex" })
            .Where(name => Has(name, session.Arguments)).ToArray();
        if (activeFlags.Length > 0) lines.Add("Применённые аргументы оптимизации · " + string.Join(" ", activeFlags));
        if (session.Generation != null) lines.Add("Генерация · " + session.Generation);
        if (session.Resources != null)
        {
            var sample = session.Resources;
            lines.Add("Ресурсы при открытии · ЦП " + Metric(sample.Cpu, false) + " · GPU " + Metric(sample.Gpu, false) +
                " · ОЗУ " + Metric(sample.Ram, true) + " · VRAM " + Metric(sample.Vram, true));
        }
        if (session.PeakRam.HasValue || session.PeakVram.HasValue)
            lines.Add("Пик за последние 5 минут · ОЗУ " + Metric(session.PeakRam, true) + " · VRAM " + Metric(session.PeakVram, true));
        return string.Join("\n", lines);
    }

    private static string Metric(double? value, bool bytes)
    {
        if (!value.HasValue) return "—";
        return bytes ? (value.Value / 1073741824d).ToString("0.##") + " ГБ" : value.Value.ToString("0.#") + "%";
    }

    private static bool UsesCpu(AdvisorSession session)
    {
        return session?.Device?.StartsWith("cpu", StringComparison.OrdinalIgnoreCase) == true || Values("--use-cpu", session?.Arguments)
            .Any(IsCpuModule);
    }

    private bool CpuInDraft() { return Values("--use-cpu").Any(IsCpuModule); }

    private static bool IsCpuModule(string module)
    {
        return module.Equals("all", StringComparison.OrdinalIgnoreCase) || module.Equals("sd", StringComparison.OrdinalIgnoreCase);
    }

    private bool Has(string name) { return Has(name, tokens); }

    private static bool Has(string name, List<ArgumentToken> arguments)
    {
        if (arguments == null) return false;
        return Catalog.Value.TryGetValue(name, out ArgumentOption option) ? ArgumentText.Find(arguments, option).Count > 0 :
            arguments.TakeWhile(token => token.Value != "--").Any(token => token.Value == name);
    }

    private IEnumerable<string> Values(string name) { return Values(name, tokens); }

    private static IEnumerable<string> Values(string name, List<ArgumentToken> arguments)
    {
        return arguments == null ? Enumerable.Empty<string>() :
            ArgumentText.Find(arguments, Catalog.Value[name]).LastOrDefault()?.Values ?? Enumerable.Empty<string>();
    }

    private string Default(string name, string label)
    {
        object stored = defaults?.Get("txt2img/" + name + "/value");
        return WebUiCustomizationFile.IsNumber(stored) ? label + " " + stored : null;
    }

    private static WebUiCustomizationFile ReadConfig(WebUiSession webUi, bool appearance)
    {
        try
        {
            var file = WebUiCustomizationFile.Read(webUi.CustomizationPath(appearance));
            return file.LoadError == null && file.Exists ? file : null;
        }
        catch (Exception exception) when (exception is IOException || exception is ArgumentException ||
            exception is UnauthorizedAccessException || exception is NotSupportedException || exception is FormatException) { return null; }
    }
}
