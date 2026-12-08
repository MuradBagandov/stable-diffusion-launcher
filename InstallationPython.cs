using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class InstallationPython
{
    private const string Section = "Python и видеокарта";
    private const string Marker = "SD_LAUNCHER_PYTHON=";
    private const string Probe = @"
import json, sys

report = {'python': sys.version.split()[0], 'devices': []}
try:
    import torch
    report['torch'] = str(torch.__version__)
except Exception as error:
    report['torchError'] = str(error)[:350]
else:
    try:
        if len(sys.argv) > 1:
            import torch_directml
            report['backend'] = 'DirectML'
            report['devices'] = [torch_directml.device_name(i) for i in range(torch_directml.device_count())]
        elif torch.cuda.is_available():
            hip = getattr(torch.version, 'hip', None)
            report['backend'] = 'ROCm ' + hip if hip else 'CUDA ' + str(torch.version.cuda or '')
            report['devices'] = [torch.cuda.get_device_name(i) for i in range(torch.cuda.device_count())]
        elif getattr(torch, 'xpu', None) is not None and torch.xpu.is_available():
            report['backend'] = 'XPU'
            report['devices'] = [torch.xpu.get_device_name(i) for i in range(torch.xpu.device_count())]
        elif getattr(torch.version, 'hip', None):
            report['backend'] = 'ROCm ' + torch.version.hip
        elif getattr(torch.version, 'cuda', None):
            report['backend'] = 'CUDA ' + torch.version.cuda
    except Exception as error:
        report['gpuError'] = str(error)[:350]
print('SD_LAUNCHER_PYTHON=' + json.dumps(report))
";

    private sealed class RuntimeInfo
    {
        public string python { get; set; }
        public string torch { get; set; }
        public string torchError { get; set; }
        public string backend { get; set; }
        public string gpuError { get; set; }
        public string[] devices { get; set; }
    }

    internal static void Check(InstallationReport report, BatchFile batch, WebUiSession webUi, CancellationToken token)
    {
        bool useCpu = webUi?.Find("--use-cpu", 'm')?.Values.Any(value => value.Equals("sd", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("all", StringComparison.OrdinalIgnoreCase)) == true;
        RuntimeInfo runtime = null;
        try
        {
            string path = FindInterpreter(batch, out string pendingEnvironment);
            if (pendingEnvironment != null)
                report.Add(Section, "Виртуальное окружение", "Python окружения пока недоступен · " + pendingEnvironment,
                    InstallationCheckLevel.Warning);

            if (path == null)
                report.Add(Section, "Python", "Интерпретатор не найден. Проверьте PYTHON в webui-user.bat и переменную PATH.",
                    InstallationCheckLevel.Warning);
            else
            {
                report.Add(Section, "Интерпретатор Python", path);
                runtime = ReadRuntime(path, batch, webUi, token);
            }
        }
        catch (Exception exception) when (InstallationCheck.IsReadError(exception) || exception is Win32Exception ||
            exception is TimeoutException || exception is AggregateException)
        {
            report.Add(Section, "Проверка Python", exception.Message, InstallationCheckLevel.Warning);
        }

        string[] devices = runtime?.devices ?? Array.Empty<string>();
        if (runtime != null)
        {
            report.Add(Section, "Версия Python", runtime.python, InstallationCheckLevel.Ready);
            report.Add(Section, "PyTorch", runtime.torch ?? "Загрузка не удалась · " + runtime.torchError,
                runtime.torch == null ? InstallationCheckLevel.Warning : InstallationCheckLevel.Ready);
            if (!string.IsNullOrWhiteSpace(runtime.backend))
                report.Add(Section, "Бэкенд PyTorch", runtime.backend.Trim());
            if (runtime.torch != null)
            {
                if (devices.Length == 0)
                    report.Add(Section, "Видеокарта в PyTorch", "Доступный GPU не обнаружен" +
                        (string.IsNullOrWhiteSpace(runtime.gpuError) ? "" : " · " + runtime.gpuError),
                        useCpu ? InstallationCheckLevel.Information : InstallationCheckLevel.Warning);
                else
                    report.Add(Section, "Видеокарты в PyTorch", string.Join("\n", devices.Select((device, index) => index + " · " + device)),
                        InstallationCheckLevel.Ready);
            }
        }

        if (devices.Length == 0)
        {
            var adapters = AdvisorHardware.VideoAdapters();
            if (adapters.Count != 0) report.Add(Section, "Видеокарты в Windows", string.Join("\n", adapters));
        }

        if (useCpu) report.Add(Section, "Режим генерации", "ЦП выбран аргументом --use-cpu");
        string deviceId = webUi?.Value("--device-id");
        if (deviceId != null)
        {
            bool missing = devices.Length != 0 && (!int.TryParse(deviceId, out int index) || index < 0 || index >= devices.Length);
            report.Add(Section, "Номер устройства из --device-id",
                missing ? deviceId + " · нет среди обнаруженных устройств" : deviceId,
                missing ? InstallationCheckLevel.Warning : InstallationCheckLevel.Information);
        }
    }

    internal static string FindInterpreter(BatchFile batch, out string pendingEnvironment)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(batch.Path));
        string venv = batch.ReadSetting("VENV_DIR") ?? Environment.GetEnvironmentVariable("VENV_DIR");
        string skipVenv = batch.ReadSetting("SKIP_VENV") ?? Environment.GetEnvironmentVariable("SKIP_VENV");
        pendingEnvironment = null;
        if (venv != "-" && skipVenv != "1")
        {
            string venvDirectory = Path.Combine(folder, "venv");
            if (!string.IsNullOrWhiteSpace(venv)) venvDirectory = Path.GetFullPath(Path.Combine(folder, ExpandPath(venv, folder)));
            string interpreter = Path.Combine(venvDirectory, "Scripts", "python.exe");
            if (File.Exists(interpreter)) return interpreter;
            if (!string.IsNullOrWhiteSpace(venv) || File.Exists(Path.Combine(folder, "webui.bat")))
                pendingEnvironment = interpreter;
        }

        string configured = batch.ReadSetting("PYTHON") ?? Environment.GetEnvironmentVariable("PYTHON");
        if (string.IsNullOrWhiteSpace(configured)) configured = "python.exe";
        string name = ExpandPath(configured, folder);
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";
        string local = Path.Combine(folder, name);
        if (IsPythonFile(local)) return Path.GetFullPath(local);
        if (Path.GetFileName(name) != name) return null;

        string path = batch.ReadSetting("PATH") ?? Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string entry in ExpandPath(path, folder).Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            try
            {
                string candidate = Path.Combine(folder, entry.Trim().Trim('"'), name);
                if (IsPythonFile(candidate)) return Path.GetFullPath(candidate);
            }
            catch (ArgumentException) { }
        }
        if (!name.Equals("python.exe", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (string portable in new[] { @"python\python.exe", @"system\python\python.exe" })
        {
            string candidate = Path.Combine(folder, portable);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string ExpandPath(string value, string folder)
    {
        string expanded = Regex.Replace(value, @"%~dp0", _ => folder + Path.DirectorySeparatorChar, RegexOptions.IgnoreCase);
        return Environment.ExpandEnvironmentVariables(expanded);
    }

    private static bool IsPythonFile(string path)
    {
        return Regex.IsMatch(Path.GetFileName(path), @"^python(?:\d+(?:\.\d+)*)?\.exe$", RegexOptions.IgnoreCase) &&
            path.IndexOf(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase) < 0 && File.Exists(path);
    }

    private static RuntimeInfo ReadRuntime(string python, BatchFile batch, WebUiSession webUi, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var start = new ProcessStartInfo
        {
            FileName = python, Arguments = "-I -B -c \"" + Probe + "\"",
            WorkingDirectory = Path.GetDirectoryName(batch.Path), CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        if (webUi?.Find("--use-directml", 'f') != null || webUi?.Find("--directml", 'f') != null) start.Arguments += " directml";
        foreach (string variable in new[] { "CUDA_VISIBLE_DEVICES", "HIP_VISIBLE_DEVICES" })
            if (batch.TryGetVisibleDevices(variable, out string value))
            {
                if (string.IsNullOrEmpty(value)) start.EnvironmentVariables.Remove(variable);
                else start.EnvironmentVariables[variable] = value;
            }
        token.ThrowIfCancellationRequested();

        using (var process = Process.Start(start))
        {
            if (process == null) throw new InvalidOperationException("Не удалось запустить выбранный Python.");
            try
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> error = process.StandardError.ReadToEndAsync();
                while (!process.WaitForExit(125))
                {
                    token.ThrowIfCancellationRequested();
                    if (clock.Elapsed > TimeSpan.FromSeconds(15))
                        throw new TimeoutException("Python не завершил проверку за 15 секунд.");
                }
                token.ThrowIfCancellationRequested();
                if (!Task.WaitAll(new Task[] { output, error }, 1000, token))
                    throw new IOException("Не удалось дочитать ответ Python.");

                string result = output.Result.Split('\n').LastOrDefault(line => line.StartsWith(Marker, StringComparison.Ordinal));
                if (result == null)
                    throw new InvalidOperationException("Python не вернул данные проверки. Код выхода " + process.ExitCode + ".");
                RuntimeInfo runtime = new JavaScriptSerializer().Deserialize<RuntimeInfo>(result.Substring(Marker.Length));
                return runtime ?? throw new InvalidOperationException("Ответ Python не содержит результатов.");
            }
            finally
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception exception) when (exception is InvalidOperationException || exception is Win32Exception) { }
            }
        }
    }
}
