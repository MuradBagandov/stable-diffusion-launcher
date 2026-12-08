using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

internal enum InstallationCheckLevel { Information, Ready, Warning, Error }

internal sealed class InstallationCheckRow
{
    internal readonly string Section, Label, Value;
    internal readonly InstallationCheckLevel Level;

    internal InstallationCheckRow(string section, string label, string value, InstallationCheckLevel level)
    {
        Section = section;
        Label = label;
        Value = value;
        Level = level;
    }
}

internal sealed class InstallationReport
{
    internal readonly List<InstallationCheckRow> Rows = new List<InstallationCheckRow>();

    internal void Add(string section, string label, string value, InstallationCheckLevel level = InstallationCheckLevel.Information)
    {
        Rows.Add(new InstallationCheckRow(section, label, value, level));
    }
}

internal static class InstallationCheck
{
    private const string Installation = "Установка";
    private const string Models = "Контрольные точки";
    private const string Output = "Сохранение изображений";
    private const string Network = "Порт WebUI";

    internal static InstallationReport Run(string batchPath, string arguments, int[] reservedPorts, CancellationToken token)
    {
        var report = new InstallationReport();
        BatchFile batch;
        try
        {
            batch = BatchFile.Read(batchPath);
            report.Add(Installation, BatchFile.Name, "Файл доступен", InstallationCheckLevel.Ready);
        }
        catch (Exception exception) when (IsReadError(exception))
        {
            report.Add(Installation, BatchFile.Name, exception.Message, InstallationCheckLevel.Error);
            return report;
        }

        if (batch.EditRestriction != null)
            report.Add(Installation, "Строка COMMANDLINE_ARGS", batch.EditRestriction, InstallationCheckLevel.Warning);

        WebUiSession webUi;
        try { webUi = new WebUiSession(batchPath, arguments ?? batch.Arguments); }
        catch (FormatException exception)
        {
            report.Add(Installation, "Аргументы запуска", exception.Message, InstallationCheckLevel.Error);
            InstallationPython.Check(report, batch, null, token);
            return report;
        }

        CheckSection(report, Installation, () =>
        {
            DescribeDirectory(report, Installation, "Папка данных", webUi.DataDirectory);
            string space = FreeSpace(webUi.DataDirectory);
            if (space != null) report.Add(Installation, "Свободно на диске данных", space);
        });
        token.ThrowIfCancellationRequested();
        InstallationPython.Check(report, batch, webUi, token);
        CheckSection(report, Models, () => CheckModels(report, webUi, token));
        CheckSection(report, Output, () => CheckOutput(report, webUi, token));
        CheckSection(report, Network, () => CheckPort(report, webUi, reservedPorts));
        token.ThrowIfCancellationRequested();
        return report;
    }

    private static void CheckSection(InstallationReport report, string section, Action check)
    {
        try { check(); }
        catch (Exception exception) when (IsReadError(exception))
        {
            report.Add(section, "Проверка", exception.Message, InstallationCheckLevel.Error);
        }
    }

    private static void DescribeDirectory(InstallationReport report, string section, string label, string directory)
    {
        if (!Directory.Exists(directory))
        {
            report.Add(section, label, "Папка не найдена · " + directory, InstallationCheckLevel.Warning);
            return;
        }

        using (var files = Directory.EnumerateFileSystemEntries(directory).GetEnumerator()) files.MoveNext();
        report.Add(section, label, directory, InstallationCheckLevel.Ready);
    }

    private static void CheckModels(InstallationReport report, WebUiSession webUi, CancellationToken token)
    {
        string models = webUi.Resolve(webUi.Value("--models-dir"), Path.Combine(webUi.DataDirectory, "models"));
        string defaults = Path.Combine(models, "Stable-diffusion");
        string extra = webUi.Resolve(webUi.Value("--ckpt-dir"), null);
        DescribeDirectory(report, Models, "Папка моделей", models);

        var checkpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CountModels(report, "Стандартная папка", defaults, checkpoints, token);
        if (extra != null && !string.Equals(defaults, extra, StringComparison.OrdinalIgnoreCase))
            CountModels(report, "Папка из --ckpt-dir", extra, checkpoints, token);

        string checkpoint = webUi.Resolve(webUi.Value("--ckpt"), null);
        if (checkpoint != null)
        {
            if (File.Exists(checkpoint))
            {
                if (IsCheckpoint(checkpoint)) checkpoints.Add(checkpoint);
                report.Add(Models, "Модель из --ckpt", checkpoint, InstallationCheckLevel.Ready);
            }
            else report.Add(Models, "Модель из --ckpt", "Файл не найден · " + checkpoint, InstallationCheckLevel.Error);
        }
        report.Add(Models, "Уникальные модели", checkpoints.Count.ToString(CultureInfo.CurrentCulture),
            checkpoints.Count > 0 ? InstallationCheckLevel.Ready : InstallationCheckLevel.Warning);
    }

    private static void CountModels(InstallationReport report, string label, string directory,
        HashSet<string> checkpoints, CancellationToken token)
    {
        if (!Directory.Exists(directory))
        {
            report.Add(Models, label, "Папка не найдена · " + directory);
            return;
        }

        int count = 0;
        var pending = new Stack<string>();
        pending.Push(directory);
        try
        {
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                string path = pending.Pop();
                foreach (string file in Directory.EnumerateFiles(path))
                {
                    token.ThrowIfCancellationRequested();
                    if (!IsCheckpoint(file)) continue;
                    checkpoints.Add(file);
                    count++;
                }
                foreach (string child in Directory.EnumerateDirectories(path))
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
            }
            report.Add(Models, label, count + " · " + directory);
        }
        catch (Exception exception) when (IsReadError(exception))
        {
            report.Add(Models, label, directory + "\nПроверка неполная · " + exception.Message, InstallationCheckLevel.Warning);
        }
    }

    private static bool IsCheckpoint(string file)
    {
        return file.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".vae.safetensors", StringComparison.OrdinalIgnoreCase) ||
            file.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".vae.ckpt", StringComparison.OrdinalIgnoreCase);
    }

    private static void CheckOutput(InstallationReport report, WebUiSession webUi, CancellationToken token)
    {
        string path = webUi.CustomizationPath(true);
        var settings = webUi.ReadSettings();
        report.Add(Output, "Настройки WebUI", settings != null ? path : "Используются стандартные пути · " + path);
        string text = webUi.ResultsDirectory("txt2img", settings);
        string image = webUi.ResultsDirectory("img2img", settings);
        if (string.Equals(text, image, StringComparison.OrdinalIgnoreCase))
            CheckWrite(report, "Общая папка txt2img и img2img", text, token);
        else
        {
            CheckWrite(report, "Из текста · txt2img", text, token);
            CheckWrite(report, "Из изображения · img2img", image, token);
        }
    }

    private static void CheckWrite(InstallationReport report, string label, string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool exists = Directory.Exists(directory);
        string message;
        var level = InstallationCheckLevel.Ready;
        try
        {
            string parent = directory;
            while (parent != null && !Directory.Exists(parent))
            {
                if (File.Exists(parent)) throw new IOException("Путь к папке занят файлом.");
                parent = Path.GetDirectoryName(parent);
            }
            if (parent == null) throw new DirectoryNotFoundException("Родительская папка недоступна.");

            using (var probe = new FileStream(Path.Combine(parent, ".sd-launcher-write-" + Guid.NewGuid().ToString("N") + ".tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose))
            {
                probe.WriteByte(0);
                probe.Flush();
            }
            message = exists ? "Запись доступна" : "Папка ещё не создана. Запись в родительскую папку доступна";
        }
        catch (Exception exception) when (IsReadError(exception))
        {
            level = InstallationCheckLevel.Warning;
            message = "Пробная запись не удалась · " + exception.Message;
        }
        string space = FreeSpace(directory);
        report.Add(Output, label, directory + "\n" + message + (space == null ? "" : " · свободно " + space), level);
    }

    private static string FreeSpace(string path)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(path));
            return drive.IsReady ?
                (drive.AvailableFreeSpace / 1073741824d).ToString("0.0", CultureInfo.CurrentCulture) + " ГБ (" + drive.Name + ")" : null;
        }
        catch (Exception exception) when (IsReadError(exception)) { return null; }
    }

    private static void CheckPort(InstallationReport report, WebUiSession webUi, int[] reservedPorts)
    {
        OptionOccurrence option = webUi.Find("--port", 't');
        int requested = SessionWorker.RequestedPort(option);
        int available = SessionWorker.ChoosePort(requested, reservedPorts);
        report.Add(Network, option == null ? "Порт по умолчанию" : "Порт из --port",
            requested + (available == requested ? " · свободен на момент проверки" : " · занят или зарезервирован"),
            available == requested ? InstallationCheckLevel.Ready : InstallationCheckLevel.Warning);
        if (available != requested)
            report.Add(Network, "Свободный вариант", available.ToString(CultureInfo.CurrentCulture), InstallationCheckLevel.Ready);
    }

    internal static bool IsReadError(Exception exception)
    {
        return exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException ||
            exception is InvalidOperationException || exception is NotSupportedException || exception is FormatException ||
            exception is System.Security.SecurityException;
    }
}
