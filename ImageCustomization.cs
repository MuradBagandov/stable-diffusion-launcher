using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

internal static class ImageCustomization
{
    private const int Limit = 1024 * 1024;
    private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Regex FirstSetting = new Regex(@"^Steps:\s*\d+(?=\s*,|\s*$)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
    private static readonly Regex Parameter = new Regex("(?:^|,\\s*)(?<key>[\\w][\\w .-]*):\\s*(?<value>\"(?:\\\\.|[^\"\\\\])*\"|[^,]*)",
        RegexOptions.CultureInvariant);
    private static readonly Regex Negative = new Regex(@"^Negative prompt:\s*", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    internal static Dictionary<string, string> Read(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var reader = new BinaryReader(stream))
        {
            byte[] signature = reader.ReadBytes(PngSignature.Length);
            string metadata;
            if (signature.SequenceEqual(PngSignature)) metadata = ReadPng(reader);
            else if (signature.Length >= 2 && signature[0] == 0xff && signature[1] == 0xd8)
            {
                stream.Position = 2;
                metadata = JpegGenerationMetadata.Read(reader, text => FirstSetting.IsMatch(text));
            }
            else throw new InvalidDataException("Выберите изображение PNG, JPG или JPEG.");
            if (metadata == null) throw new InvalidDataException("В изображении нет параметров генерации AUTOMATIC1111.");
            return Parse(metadata);
        }
    }

    private static string ReadPng(BinaryReader reader)
    {
        Stream stream = reader.BaseStream;
        while (stream.Length - stream.Position >= 12)
        {
            uint length = ReadBigEndian(reader);
            byte[] type = reader.ReadBytes(4);
            if (length + 4L > stream.Length - stream.Position) throw new InvalidDataException("Структура PNG повреждена.");
            string kind = Encoding.ASCII.GetString(type);
            if (kind == "IEND") break;
            if (length > Limit || (kind != "tEXt" && kind != "zTXt" && kind != "iTXt"))
            {
                stream.Seek(length + 4L, SeekOrigin.Current);
                continue;
            }
            byte[] data = reader.ReadBytes((int)length);
            uint crc = ReadBigEndian(reader);
            int keyword = Array.IndexOf(data, (byte)0);
            if (keyword != 10 || !string.Equals(Latin1.GetString(data, 0, keyword), "parameters", StringComparison.OrdinalIgnoreCase)) continue;
            if (Crc(type, data) != crc) throw new InvalidDataException("Метаданные PNG повреждены.");
            return Text(kind, data, keyword + 1);
        }
        return null;
    }

    private static uint ReadBigEndian(BinaryReader reader)
    {
        return (uint)reader.ReadByte() * 16777216 + (uint)reader.ReadByte() * 65536 + (uint)reader.ReadByte() * 256 + reader.ReadByte();
    }

    private static uint Crc(byte[] type, byte[] data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in type.Concat(data))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0u);
        }
        return ~crc;
    }

    private static string Text(string kind, byte[] data, int start)
    {
        if (kind == "tEXt") return Latin1.GetString(data, start, data.Length - start);
        if (kind == "zTXt" && start < data.Length && data[start] == 0) return Inflate(data, start + 1, Latin1);
        if (kind == "iTXt" && start + 2 < data.Length && data[start] <= 1 && data[start + 1] == 0)
        {
            int lang = Array.IndexOf(data, (byte)0, start + 2);
            int description = lang < 0 ? -1 : Array.IndexOf(data, (byte)0, lang + 1);
            if (description >= 0)
                return data[start] == 1 ? Inflate(data, description + 1, Utf8) : Utf8.GetString(data, description + 1, data.Length - description - 1);
        }
        throw new InvalidDataException("Не удалось прочитать текстовый блок PNG.");
    }

    private static string Inflate(byte[] data, int start, Encoding encoding)
    {
        if (data.Length - start < 7 || (data[start] & 15) != 8 || data[start] >> 4 > 7 ||
            (data[start] * 256 + data[start + 1]) % 31 != 0 || (data[start + 1] & 32) != 0)
            throw new InvalidDataException("Сжатые метаданные PNG повреждены.");
        using (var input = new MemoryStream(data, start + 2, data.Length - start - 6, false))
        using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
        using (var output = new MemoryStream())
        {
            var buffer = new byte[4096];
            int count;
            while ((count = deflate.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (output.Length + count > Limit) throw new InvalidDataException("Метаданные PNG слишком велики.");
                output.Write(buffer, 0, count);
            }
            return encoding.GetString(output.GetBuffer(), 0, (int)output.Length);
        }
    }

    internal static Dictionary<string, string> Parse(string text)
    {
        var matches = FirstSetting.Matches(text);
        if (matches.Count == 0) throw new InvalidDataException("Не удалось распознать параметры генерации AUTOMATIC1111.");
        int start = matches[matches.Count - 1].Index;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Parameter.Matches(text.Substring(start)))
        {
            string value = match.Groups["value"].Value.Trim();
            if (value.StartsWith("\"", StringComparison.Ordinal) && value.EndsWith("\"", StringComparison.Ordinal))
                value = WebUiCustomizationFile.ParseValue(value) as string ?? value;
            result[match.Groups["key"].Value.Trim()] = value;
        }

        string prompts = text.Substring(0, start).TrimEnd('\r', '\n');
        Match negative = Negative.Match(prompts);
        result["Prompt"] = negative.Success ? prompts.Substring(0, negative.Index).TrimEnd('\r', '\n') : prompts;
        result["Negative prompt"] = negative.Success ? prompts.Substring(negative.Index + negative.Length) : "";
        if (result.TryGetValue("Size", out string size))
        {
            var dimensions = Regex.Match(size, @"^(\d+)\s*[xX×]\s*(\d+)$", RegexOptions.CultureInvariant);
            if (dimensions.Success)
            {
                result["Width"] = dimensions.Groups[1].Value;
                result["Height"] = dimensions.Groups[2].Value;
            }
        }
        return result;
    }

    internal static string ValueFor(CustomizationEntry entry, IDictionary<string, string> metadata)
    {
        string name = entry.Name;
        if (name == "Sampling steps") name = "Steps";
        else if (name == "Sampling method") name = "Sampler";
        if (!new[] { "Width", "Height", "Steps", "CFG Scale", "Sampler", "Schedule type", "Seed", "Prompt", "Negative prompt",
            "Denoising strength" }.Contains(name) || !entry.Fields.Contains("value")) return null;
        if (metadata.TryGetValue(name, out string value)) return value;
        return name == "Schedule type" && metadata.TryGetValue("Scheduler", out value) ? value : null;
    }

    internal static object ConvertFor(CustomizationEntry entry, string value)
    {
        if (!entry.NumericValue) return value;
        if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal parsed)) return parsed;
        throw new FormatException("Ожидается числовое значение.");
    }
}
