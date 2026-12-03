using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class ArgumentOption
{
    internal string Group, Name, Description, EnglishDescription, Default;
    internal string[] Names, Choices;
    internal char Kind;

    internal bool IsFlag { get { return Kind == 'f'; } }
    internal bool IsRepeated { get { return Kind == 'P' || Kind == 'D'; } }

    internal static List<ArgumentOption> ReadCatalog()
    {
        var result = new List<ArgumentOption>();
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("catalog.tsv"))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            string group = "";
            for (string line = reader.ReadLine(); line != null; line = reader.ReadLine())
            {
                if (line.StartsWith("["))
                {
                    group = line.Trim('[', ']');
                    continue;
                }

                string[] fields = line.Split('\t');
                string[] names = fields[0].Split('|');
                string detail = fields[1].Length > 1 ? fields[1].Substring(2) : "";
                result.Add(new ArgumentOption
                {
                    Group = group, Names = names, Name = names[0], Kind = fields[1][0],
                    Default = detail.Split('|')[0], Choices = detail.Split('|'), Description = fields[2],
                    EnglishDescription = fields[3]
                });
            }
        }
        return result;
    }
}

internal sealed class ArgumentToken
{
    internal int Index;
    internal string Value, Source;
}

internal sealed class OptionOccurrence
{
    internal int Index, Length;
    internal List<string> Values = new List<string>();
}

internal static class ArgumentText
{
    private static readonly Regex SafeToken = new Regex(@"^[a-zA-Z0-9_@%+=:,./-]+$");
    private static readonly Regex NegativeNumber = new Regex(@"^-(?:[0-9]+|[0-9]*\.[0-9]+)$");

    // AUTOMATIC1111 reads COMMANDLINE_ARGS with Python's POSIX shlex.split.
    internal static List<ArgumentToken> Parse(string text)
    {
        var result = new List<ArgumentToken>();
        int position = 0;
        while (position < text.Length)
        {
            if (IsWhitespace(text[position]))
            {
                position++;
                continue;
            }

            int start = position;
            var value = new StringBuilder();
            char quote = '\0';
            while (position < text.Length)
            {
                char current = text[position++];
                if (quote == '\0' && IsWhitespace(current))
                {
                    position--;
                    break;
                }

                switch (current)
                {
                    case '"':
                    case '\'':
                        if (quote == '\0') quote = current;
                        else if (current == quote) quote = '\0';
                        else value.Append(current);
                        break;
                    case '\\':
                        if (quote == '\'')
                        {
                            value.Append(current);
                            break;
                        }
                        if (position == text.Length)
                            throw new FormatException("После обратной косой черты нужен символ или закрывающая кавычка.");
                        if (quote == '"' && text[position] != '"' && text[position] != '\\')
                        {
                            value.Append(current);
                            break;
                        }
                        value.Append(text[position++]);
                        break;
                    default:
                        value.Append(current);
                        break;
                }
            }

            if (quote != '\0') throw new FormatException("Закройте кавычки в строке аргументов.");
            result.Add(new ArgumentToken { Index = start, Value = value.ToString(), Source = text.Substring(start, position - start) });
        }
        return result;
    }

    private static bool IsWhitespace(char value)
    {
        return value == ' ' || value == '\r' || value == '\n' || value == '\t';
    }

    internal static string Quote(string value)
    {
        if (SafeToken.IsMatch(value) && !value.Contains("\n")) return value;
        return "'" + value.Replace("'", "'\"'\"'") + "'";
    }

    private static bool IsOptionBoundary(string token)
    {
        return token.Length > 1 && token[0] == '-' && !NegativeNumber.IsMatch(token);
    }

    internal static List<OptionOccurrence> Find(List<ArgumentToken> tokens, ArgumentOption option)
    {
        var found = new List<OptionOccurrence>();
        for (int i = 0; i < tokens.Count && tokens[i].Value != "--"; i++)
        {
            string token = tokens[i].Value;
            int equals = token.IndexOf('=');
            string name = equals < 0 ? token : token.Substring(0, equals);
            if (!option.Names.Contains(name, StringComparer.Ordinal)) continue;

            var entry = new OptionOccurrence { Index = i, Length = 1 };
            if (!option.IsFlag && equals >= 0)
                entry.Values.Add(token.Substring(equals + 1));
            if (!option.IsFlag && equals < 0)
            {
                while (i + entry.Length < tokens.Count && !IsOptionBoundary(tokens[i + entry.Length].Value))
                {
                    entry.Values.Add(tokens[i + entry.Length].Value);
                    entry.Length++;
                    if (option.Kind != 'm') break;
                }
            }

            found.Add(entry);
            i += entry.Length - 1;
        }
        return found;
    }

    internal static string Update(List<ArgumentToken> tokens, ArgumentOption option, IList<string> values)
    {
        List<OptionOccurrence> occurrences = Find(tokens, option);
        List<string> pieces = tokens.Select(token => token.Source).ToList();
        var replacement = new List<string>();
        if (values != null)
        {
            if (option.IsFlag) replacement.Add(option.Name);
            else if (option.Kind == 'm')
            {
                replacement.Add(option.Name);
                replacement.AddRange(values.Select(Quote));
            }
            else
            {
                foreach (string value in values)
                {
                    if (IsOptionBoundary(value)) replacement.Add(option.Name + "=" + Quote(value));
                    else
                    {
                        replacement.Add(option.Name);
                        replacement.Add(Quote(value));
                    }
                }
            }
        }

        for (int i = occurrences.Count - 1; i >= 0; i--)
            pieces.RemoveRange(occurrences[i].Index, occurrences[i].Length);

        int index = occurrences.Count > 0 ? occurrences[0].Index : tokens.FindIndex(token => token.Value == "--");
        if (index < 0) index = pieces.Count;
        pieces.InsertRange(index, replacement);
        return string.Join(" ", pieces);
    }

    internal static string NormalizeLineEntry(string text)
    {
        if (text.Any(value => value != '\t' && char.IsControl(value)))
            throw new FormatException("Введите аргументы в одну строку без управляющих символов.");
        return TrimParsedTokens(text, Parse(text));
    }

    internal static string TrimOutsideTokens(string text)
    {
        try { return TrimParsedTokens(text, Parse(text)); }
        catch (FormatException) { return text; }
    }

    private static string TrimParsedTokens(string text, List<ArgumentToken> tokens)
    {
        if (tokens.Count == 0) return "";
        ArgumentToken first = tokens[0];
        ArgumentToken last = tokens[tokens.Count - 1];
        return text.Substring(first.Index, last.Index + last.Source.Length - first.Index);
    }
}
