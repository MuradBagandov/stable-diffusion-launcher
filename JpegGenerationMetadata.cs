using System;
using System.IO;
using System.Linq;
using System.Text;

internal static class JpegGenerationMetadata
{
    private static readonly byte[] ExifSignature = { 69, 120, 105, 102, 0, 0 };
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private const int Tiff = 6;
    private const ushort ExifDirectory = 0x8769;
    private const ushort UserComment = 0x9286;
    private const ushort ImageDescription = 0x010e;

    internal static string Read(BinaryReader reader, Func<string, bool> containsSettings)
    {
        string fallback = null;
        Stream stream = reader.BaseStream;
        try
        {
            while (stream.Position < stream.Length)
            {
                if (reader.ReadByte() != 0xff) throw new InvalidDataException("Структура JPEG повреждена.");
                byte marker;
                do { marker = reader.ReadByte(); } while (marker == 0xff);
                if (marker == 0xda || marker == 0xd9) break;
                if (marker == 0x01 || (marker >= 0xd0 && marker <= 0xd7)) continue;
                int size = reader.ReadByte() * 256 + reader.ReadByte() - 2;
                if (size < 0 || size > stream.Length - stream.Position) throw new InvalidDataException("Структура JPEG повреждена.");
                if (marker == 0xe1)
                {
                    byte[] data = reader.ReadBytes(size);
                    string comment = ReadExif(data, containsSettings, out string description);
                    if (comment != null) return comment;
                    if (fallback == null && description != null && containsSettings(description)) fallback = description;
                }
                else if (marker == 0xfe && fallback == null)
                {
                    string comment = DecodeText(reader.ReadBytes(size), 0, size);
                    if (containsSettings(comment)) fallback = comment;
                }
                else stream.Seek(size, SeekOrigin.Current);
            }
        }
        catch (EndOfStreamException exception) { throw new InvalidDataException("Структура JPEG повреждена.", exception); }
        return fallback;
    }

    private static string ReadExif(byte[] data, Func<string, bool> containsSettings, out string description)
    {
        description = null;
        if (data.Length < Tiff + 8 || !data.Take(Tiff).SequenceEqual(ExifSignature)) return null;
        bool littleEndian = data[Tiff] == 'I' && data[Tiff + 1] == 'I';
        if (!littleEndian && (data[Tiff] != 'M' || data[Tiff + 1] != 'M')) return null;
        if (Number(data, Tiff + 2, 2, littleEndian) != 42) return null;
        uint root = Number(data, Tiff + 4, 4, littleEndian);
        var imageDescription = Field(data, littleEndian, root, ImageDescription, 2);
        if (imageDescription.Count != 0) description = DecodeText(data, imageDescription.Offset, imageDescription.Count);
        var exif = Field(data, littleEndian, root, ExifDirectory, 4);
        if (exif.Count != 4) return null;
        uint directory = Number(data, exif.Offset, 4, littleEndian);
        var comment = Field(data, littleEndian, directory, UserComment, 7);
        if (comment.Count == 0) comment = Field(data, littleEndian, directory, UserComment, 2);
        return DecodeComment(comment, containsSettings);
    }

    private static ArraySegment<byte> Field(byte[] data, bool littleEndian, uint offset, ushort tag, ushort type)
    {
        long start = Tiff + (long)offset;
        if (start + 2 > data.Length) return default(ArraySegment<byte>);
        int entries = (int)Number(data, (int)start, 2, littleEndian);
        if (start + 2L + entries * 12L > data.Length) return default(ArraySegment<byte>);
        for (int i = 0; i < entries; i++)
        {
            int entry = (int)start + 2 + i * 12;
            if (Number(data, entry, 2, littleEndian) != tag || Number(data, entry + 2, 2, littleEndian) != type) continue;
            long length = Number(data, entry + 4, 4, littleEndian) * (type == 4 ? 4L : 1L);
            long position = length <= 4 ? entry + 8 : Tiff + (long)Number(data, entry + 8, 4, littleEndian);
            if (length == 0 || position + length > data.Length) return default(ArraySegment<byte>);
            return new ArraySegment<byte>(data, (int)position, (int)length);
        }
        return default(ArraySegment<byte>);
    }

    private static uint Number(byte[] data, int index, int size, bool littleEndian)
    {
        uint result = 0;
        for (int i = 0; i < size; i++) result = (result << 8) | data[index + (littleEndian ? size - i - 1 : i)];
        return result;
    }

    private static string DecodeComment(ArraySegment<byte> bytes, Func<string, bool> containsSettings)
    {
        if (bytes.Count == 0) return null;
        byte[] data = bytes.Array;
        int start = bytes.Offset, size = bytes.Count;
        string prefix = size >= 8 ? Encoding.ASCII.GetString(data, start, 8).TrimEnd('\0') : "";
        if (prefix == "UNICODE")
        {
            // Piexif writes UTF-16BE. Also accept little-endian text from other EXIF writers.
            int length = (size - 8) & ~1;
            string big = Encoding.BigEndianUnicode.GetString(data, start + 8, length).Trim('\0', '\ufeff');
            if (containsSettings(big)) return big;
            string little = Encoding.Unicode.GetString(data, start + 8, length).Trim('\0', '\ufeff');
            return containsSettings(little) ? little : null;
        }
        if (prefix == "JIS")
        {
            string text = Encoding.GetEncoding(932).GetString(data, start + 8, size - 8).TrimEnd('\0');
            return containsSettings(text) ? text : null;
        }
        bool prefixed = prefix == "ASCII" || size >= 8 && prefix.Length == 0;
        string comment = DecodeText(data, start + (prefixed ? 8 : 0), size - (prefixed ? 8 : 0));
        return containsSettings(comment) ? comment : null;
    }

    private static string DecodeText(byte[] data, int start, int count)
    {
        try { return Utf8.GetString(data, start, count).Trim('\0', '\ufeff'); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(28591).GetString(data, start, count).TrimEnd('\0'); }
    }
}
