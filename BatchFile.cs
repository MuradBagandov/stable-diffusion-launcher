using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class BatchFile
{
    internal const string Name = "webui-user.bat";
    internal const string DefaultPath = @"C:\stable-diffusion-portable-main\webui-user.bat";
    private static readonly Encoding ByteView = Encoding.GetEncoding(28591);
    private static readonly Regex Assignment = new Regex(
        @"^(?<prefix>[ \t]*@?[ \t]*)set[ \t]+(?<quote>"")?COMMANDLINE_ARGS=(?<value>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex CodePage = new Regex(
        @"^[ \t]*@?[ \t]*chcp[ \t]+([0-9]+)(?:[ \t]*>|[ \t]*\r?$)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex VisibleDevices = new Regex(
        @"^[ \t]*@?[ \t]*set[ \t]+(?:""(?<name>(?:CUDA|HIP)_VISIBLE_DEVICES)=(?<value>[^""\r\n]*)""[ \t]*|(?<name>(?:CUDA|HIP)_VISIBLE_DEVICES)=(?<value>[^&|<>^\r\n]*))\r?$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    internal string Path { get; private set; }
    internal string Arguments { get; private set; }
    internal string EditRestriction { get; private set; }
    private byte[] original;
    private Encoding encoding;
    private int lineStart, lineLength;
    private string prefix;
    private bool delayedExpansion;

    internal bool TryGetVisibleDevices(string name, out string value)
    {
        // Inspect simple SET declarations in the already-read BAT without evaluating the script.
        Match assignment = VisibleDevices.Matches(ByteView.GetString(original)).Cast<Match>().LastOrDefault(match =>
            match.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase));
        value = assignment?.Groups["value"].Value;
        return assignment != null;
    }

    internal string ReadSetting(string name)
    {
        string text = Encoding.GetEncoding(encoding.CodePage).GetString(original).TrimStart('\ufeff');
        string pattern = @"(?im)^[ \t]*@?set[ \t]+""?" + Regex.Escape(name) + @"[ \t]*=[ \t]*(?<value>[^\r\n]*)";
        return Regex.Matches(text, pattern).Cast<Match>().LastOrDefault()?.Groups["value"].Value.Trim().Trim('"');
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    internal static BatchFile Read(string path)
    {
        if (!string.Equals(System.IO.Path.GetFileName(path), Name, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Выберите файл " + Name + ".");
        return ReadContents(path);
    }

    internal static BatchFile ReadContents(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("В папке «" + System.IO.Path.GetDirectoryName(path) + "» нет файла " + Name + ".", path);

        byte[] content = File.ReadAllBytes(path);
        string view = ByteView.GetString(content);
        int bomLength = content.Take(3).SequenceEqual(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
        string lines = view.Substring(bomLength);
        MatchCollection matches = Assignment.Matches(lines);
        if (matches.Count != 1)
            throw new FormatException("В BAT-файле должна быть одна строка set COMMANDLINE_ARGS=.");

        Match line = matches[0];
        string previous = lines.Substring(0, line.Index);
        int page = bomLength == 3 ? 65001 : OemCodePage();
        MatchCollection pages = CodePage.Matches(previous);
        if (pages.Count > 0) page = int.Parse(pages[pages.Count - 1].Groups[1].Value, CultureInfo.InvariantCulture);
        Encoding textEncoding = Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        string valueBytes = line.Groups["value"].Value.TrimEnd('\r');
        string value = textEncoding.GetString(ByteView.GetBytes(valueBytes));
        var batch = new BatchFile
        {
            Path = path,
            original = content,
            encoding = textEncoding,
            lineStart = line.Index + bomLength,
            lineLength = line.Value.TrimEnd('\r').Length,
            prefix = line.Groups["prefix"].Value,
            delayedExpansion = Regex.IsMatch(previous, @"\bsetlocal[ \t]+enabledelayedexpansion\b", RegexOptions.IgnoreCase)
        };

        string restriction;
        batch.Arguments = ArgumentText.TrimOutsideTokens(DecodeValue(value, line.Groups["quote"].Success, out restriction));
        batch.EditRestriction = restriction;
        return batch;
    }

    internal static int OemCodePage()
    {
        if (Environment.OSVersion.Platform == PlatformID.Win32NT) return (int)GetOEMCP();
        return 65001;
    }

    private static string DecodeValue(string value, bool wrapped, out string restriction)
    {
        restriction = null;
        if (wrapped)
        {
            value = value.TrimEnd(' ', '\t');
            if (!value.EndsWith("\""))
            {
                restriction = "Внешняя кавычка строки COMMANDLINE_ARGS не закрыта.";
                return value;
            }
            value = value.Substring(0, value.Length - 1);
        }

        bool doubleQuoted = wrapped;
        var result = new StringBuilder();
        for (int i = 0; i < value.Length; i++)
        {
            char current = value[i];
            if (current == '^' && !doubleQuoted)
            {
                if (i + 1 == value.Length)
                {
                    restriction = "Строка COMMANDLINE_ARGS продолжается на следующей строке BAT.";
                    break;
                }
                current = value[++i];
            }
            else if (current == '%')
            {
                if (i + 1 < value.Length && value[i + 1] == '%') i++;
                else if (i + 1 < value.Length &&
                    (value.IndexOf('%', i + 1) >= 0 || char.IsDigit(value[i + 1]) || value[i + 1] == '~' || value[i + 1] == '*'))
                    restriction = "В строке COMMANDLINE_ARGS используются подстановки переменных CMD.";
            }
            else if (current == '"') doubleQuoted = !doubleQuoted;
            else if (!doubleQuoted && "&|<>".IndexOf(current) >= 0)
                restriction = "В строке COMMANDLINE_ARGS есть дополнительные команды CMD.";

            result.Append(current);
        }
        if (doubleQuoted != wrapped)
            restriction = "В BAT-файле нарушен баланс двойных кавычек строки COMMANDLINE_ARGS.";
        return result.ToString();
    }

    internal static string EncodeValue(string value)
    {
        var encoded = new StringBuilder(value.Length);
        foreach (char current in value)
        {
            if (current == '%') encoded.Append('%');
            if ("^&|<>()\"".IndexOf(current) >= 0) encoded.Append('^');
            encoded.Append(current);
        }
        return encoded.ToString();
    }

    internal void Write(string arguments, Action rememberPrevious = null)
    {
        if (arguments == Arguments) return;
        byte[] updated = WithArguments(arguments);
        AtomicFile.Write(Path, updated, () =>
        {
            if (!File.ReadAllBytes(Path).SequenceEqual(original))
                throw new IOException("Файл BAT изменился во время сохранения. Повторите сохранение.");

            string backup = Path + ".bak";
            if (!File.Exists(backup)) File.Copy(Path, backup);
            rememberPrevious?.Invoke();
        });
    }

    internal void WriteSessionCopy(string path, string arguments)
    {
        byte[] content = WithArguments(arguments);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.Write(content, 0, content.Length);
    }

    private byte[] WithArguments(string arguments)
    {
        if (arguments == Arguments) return original;
        if (EditRestriction != null) throw new FormatException(EditRestriction);
        if (delayedExpansion && (arguments.Contains("!") || Arguments.Contains("!")))
            throw new FormatException("BAT включает отложенную подстановку CMD. Сохранение аргументов с символом ! недоступно для этого файла.");

        string line = prefix + "set COMMANDLINE_ARGS=" + EncodeValue(arguments);
        byte[] encodedLine;
        try { encodedLine = encoding.GetBytes(line); }
        catch (EncoderFallbackException)
        {
            throw new FormatException("Кодировка BAT-файла не поддерживает один из символов в аргументах.");
        }
        if (encodedLine.Length > 8191)
            throw new FormatException("Строка превышает ограничение длины команды CMD.");

        int afterLine = lineStart + lineLength;
        var updated = new byte[original.Length - lineLength + encodedLine.Length];
        Buffer.BlockCopy(original, 0, updated, 0, lineStart);
        Buffer.BlockCopy(encodedLine, 0, updated, lineStart, encodedLine.Length);
        Buffer.BlockCopy(original, afterLine, updated, lineStart + encodedLine.Length, original.Length - afterLine);

        return updated;
    }

    internal static Process Launch(string path, LaunchJob job, IntPtr input, IntPtr output)
    {
        string file = System.IO.Path.GetFileName(path);
        var start = new ProcessStartInfo
        {
            FileName = System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = @"/d /v:off /c .\" + file + " <nul",
            WorkingDirectory = System.IO.Path.GetDirectoryName(path),
            UseShellExecute = false
        };
        start.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
        if (!start.EnvironmentVariables.ContainsKey("PYTHONIOENCODING"))
            start.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        return job.Start(start, input, output);
    }
}

internal static class AtomicFile
{
    internal static void Write(string destination, byte[] bytes, Action beforeReplace = null, string backup = null)
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (beforeReplace != null) beforeReplace();
            if (File.Exists(destination)) File.Replace(temporary, destination, backup);
            else File.Move(temporary, destination);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

internal sealed class LauncherState
{
    internal string Path = BatchFile.DefaultPath;
    internal string Baseline = "";
    internal string Draft;

    internal static string Location
    {
        get
        {
            return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "StableDiffusionLauncher", "settings.txt");
        }
    }

    internal static LauncherState Read()
    {
        var state = new LauncherState();
        if (!File.Exists(Location)) return state;
        string[] fields = File.ReadAllLines(Location, Encoding.UTF8);
        if (fields.Length != 3 || string.IsNullOrWhiteSpace(fields[0]))
            throw new FormatException("Не удалось прочитать настройки лаунчера.");

        state.Path = fields[0];
        state.Baseline = fields[1];
        state.Draft = fields[2].StartsWith("=") ? fields[2].Substring(1) : null;
        return state;
    }

    internal void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Location));
        string content = string.Join("\n", Path, Baseline, Draft == null ? "" : "=" + Draft) + "\n";
        AtomicFile.Write(Location, new UTF8Encoding(false).GetBytes(content));
    }
}
