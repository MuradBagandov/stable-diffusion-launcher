using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

internal enum LogProgress { None, Steps, Total }
internal enum JournalLevel { Info, Warning, Error }

internal sealed class JournalRecords
{
    private static readonly Regex Prefix = new Regex(@"^\[(?<time>[0-9]{2}:[0-9]{2}:[0-9]{2})\] (?<level>INFO|WARN|ERROR) ", RegexOptions.Multiline);
    private static readonly Regex Error = new Regex(
        @"^\s*(?:Traceback\b|(?:\+\s*)?ExceptionGroup Traceback\b|Launch unsuccessful\b|Couldn't launch\b|Unable to create venv\b|ERROR\b|FATAL\b|[\w.]*(?:Error|Exception):)",
        RegexOptions.IgnoreCase);
    private static readonly Regex Warning = new Regex(@"\b(?:WARNING|[A-Za-z]+Warning)\b|^\s*WARN\b", RegexOptions.IgnoreCase);
    private bool inTraceback;

    internal JournalLevel Classify(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return JournalLevel.Info;
        string plain = text.TrimStart();
        if (plain.StartsWith("Traceback", StringComparison.OrdinalIgnoreCase) ||
            plain.StartsWith("ExceptionGroup Traceback", StringComparison.OrdinalIgnoreCase) ||
            plain.StartsWith("+ ExceptionGroup Traceback", StringComparison.OrdinalIgnoreCase) ||
            plain.StartsWith("During handling of the above exception", StringComparison.Ordinal) ||
            plain.StartsWith("The above exception was the direct cause", StringComparison.Ordinal))
        {
            inTraceback = true;
            return JournalLevel.Error;
        }
        bool continuation = inTraceback && char.IsWhiteSpace(text[0]);
        if (!continuation) inTraceback = false;
        if (continuation || Error.IsMatch(text) || LaunchDiagnostics.Classify(text) != LaunchIssue.Unknown) return JournalLevel.Error;
        return IsWarning(text) ? JournalLevel.Warning : JournalLevel.Info;
    }

    internal static bool IsWarning(string text) { return Warning.IsMatch(text); }

    internal static string Name(JournalLevel level)
    {
        return level == JournalLevel.Error ? "ERROR" : level == JournalLevel.Warning ? "WARN" : "INFO";
    }

    internal static string StripPrefixes(string text) { return Prefix.Replace(text, ""); }

    internal static bool TryUnwrap(ref string text, out string time, out JournalLevel level)
    {
        time = null;
        level = JournalLevel.Info;
        if (text.Length < 16 || text[0] != '[' || text[9] != ']') return false;
        Match prefix = Prefix.Match(text);
        if (!prefix.Success || prefix.Index != 0) return false;
        time = prefix.Groups["time"].Value;
        string name = prefix.Groups["level"].Value;
        level = name == "ERROR" ? JournalLevel.Error : name == "WARN" ? JournalLevel.Warning : JournalLevel.Info;
        text = text.Substring(prefix.Length);
        return true;
    }
}

internal static class LogProgressLine
{
    private static readonly Regex Ansi = new Regex(@"\x1b(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(?:\x07|\x1b\\)|[ -/]*[0-~])");
    private const string Counter = @"\A\s*(?<total>Total progress:\s*)?(?<percent>[0-9]{1,3})%\s*\|[^|]*\|\s*\d+/\d+\s*\[";
    // Match complete tqdm counters. Text appended to a counter can contain a warning or traceback.
    private static readonly Regex CompleteProgress = new Regex(
        Counter + @"[\d:]+(?:<(?:[\d:]+|\?))?,\s*(?:[\d.]+|\?)\s*(?:[kMGT]?it/s|s/it)\s*\]\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string WithoutAnsi(string text)
    {
        return text.IndexOf('\x1b') >= 0 ? Ansi.Replace(text, "") : text;
    }

    internal static LogProgress Parse(string text, out int percent)
    {
        percent = 0;
        if (!CouldBeProgress(text)) return LogProgress.None;
        Match match = CompleteProgress.Match(text);
        if (!match.Success) return LogProgress.None;
        percent = int.Parse(match.Groups["percent"].Value, CultureInfo.InvariantCulture);
        return match.Groups["total"].Success ? LogProgress.Total : LogProgress.Steps;
    }

    internal static bool IsComplete(string text)
    {
        return CouldBeProgress(text) && CompleteProgress.IsMatch(text);
    }

    private static bool CouldBeProgress(string text)
    {
        return text.Length <= 2048 && text.IndexOf('%') >= 0 && text.IndexOf('|') >= 0;
    }
}

internal sealed class SessionLogWriter
{
    private const int ProgressIntervalMs = 2000;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private readonly Stream log;
    private readonly Stopwatch time = Stopwatch.StartNew();
    private readonly JournalRecords records = new JournalRecords();
    private readonly Encoding oem;
    private readonly byte[] line = new byte[2048];
    private readonly byte[] progress = new byte[2048];
    private readonly byte[] lastCarriageLine = new byte[2048];
    private int lineLength, progressLength;
    private int lastCarriageLength = -1;
    private bool afterCarriageReturn, longLine, inProgress;
    private long nextProgressWrite;
    private DateTime received, progressTime;

    internal SessionLogWriter(Stream log, Encoding oem) { this.log = log; this.oem = oem; }

    internal void Write(byte[] buffer, int count)
    {
        received = DateTime.Now;
        int start = 0;
        for (int i = 0; i < count; i++)
        {
            byte value = buffer[i];
            if (value != '\r' && value != '\n') continue;
            WriteFragment(buffer, start, i - start);
            if (value == '\r' || !afterCarriageReturn || i > start) FinishLine(value == '\r');
            else lastCarriageLength = -1; // CRLF is an ordinary newline.
            afterCarriageReturn = value == '\r';
            start = i + 1;
        }
        if (start < count)
        {
            WriteFragment(buffer, start, count - start);
            afterCarriageReturn = false;
        }
    }

    private void WriteFragment(byte[] buffer, int start, int count)
    {
        if (count == 0) return;
        if (!longLine && count <= line.Length - lineLength)
        {
            Buffer.BlockCopy(buffer, start, line, lineLength, count);
            lineLength += count;
            return;
        }

        if (!longLine)
        {
            int prefix = line.Length - lineLength;
            Buffer.BlockCopy(buffer, start, line, lineLength, prefix);
            lineLength += prefix;
            start += prefix;
            count -= prefix;
            WriteProgress();
            WritePrefix(records.Classify(ReadLine()), received);
            log.Write(line, 0, lineLength);
            lineLength = 0;
            longLine = true;
            inProgress = false;
        }
        log.Write(buffer, start, count);
    }

    private void FinishLine(bool carriageReturn = false)
    {
        if (!longLine)
        {
            // Write the original payload bytes so the reader can still recognize UTF-8 and OEM output.
            string text = ReadLine();
            if (inProgress || Array.IndexOf(line, (byte)'%', 0, lineLength) >= 0)
            {
                if (LogProgressLine.IsComplete(text))
                {
                    Buffer.BlockCopy(line, 0, progress, 0, lineLength);
                    progressLength = lineLength;
                    progressTime = received;
                    lineLength = 0;
                    inProgress = true;
                    lastCarriageLength = -1;
                    return;
                }
                if (inProgress && string.IsNullOrWhiteSpace(text)) { lineLength = 0; return; }
            }
            JournalLevel level = records.Classify(text);
            if (carriageReturn && level == JournalLevel.Info && IsRepeatedCarriageLine())
            {
                lineLength = 0;
                return;
            }
            WriteProgress();
            WritePrefix(level, received);
            log.Write(line, 0, lineLength);
            lastCarriageLength = carriageReturn && level == JournalLevel.Info ? lineLength : -1;
            if (lastCarriageLength >= 0) Buffer.BlockCopy(line, 0, lastCarriageLine, 0, lineLength);
        }
        else lastCarriageLength = -1;
        log.WriteByte((byte)'\n');
        lineLength = 0;
        longLine = inProgress = false;
    }

    private bool IsRepeatedCarriageLine()
    {
        if (lineLength != lastCarriageLength) return false;
        for (int i = 0; i < lineLength; i++)
            if (line[i] != lastCarriageLine[i]) return false;
        return true;
    }

    internal void Flush(bool finished = false)
    {
        if (finished && (lineLength != 0 || longLine)) FinishLine();
        if (finished || time.ElapsedMilliseconds >= nextProgressWrite) WriteProgress();
        log.Flush();
    }

    private void WriteProgress()
    {
        if (progressLength == 0) return;
        WritePrefix(JournalLevel.Info, progressTime);
        log.Write(progress, 0, progressLength);
        log.WriteByte((byte)'\n');
        progressLength = 0;
        nextProgressWrite = time.ElapsedMilliseconds + ProgressIntervalMs;
    }

    private string ReadLine()
    {
        string text;
        try { text = Utf8.GetString(line, 0, lineLength); }
        catch (DecoderFallbackException) { text = oem.GetString(line, 0, lineLength); }
        return LogProgressLine.WithoutAnsi(text.TrimStart('\ufeff'));
    }

    private void WritePrefix(JournalLevel level, DateTime receivedAt)
    {
        string prefix = "[" + receivedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "] " + JournalRecords.Name(level) + " ";
        byte[] bytes = Encoding.ASCII.GetBytes(prefix);
        log.Write(bytes, 0, bytes.Length);
    }
}
