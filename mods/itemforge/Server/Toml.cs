using System.Globalization;
using System.Text;

namespace ItemForge;

/// <summary>A mistake in a TOML file or in what it says, with where it is.</summary>
public sealed class ForgeError(string message, int line) : Exception(message)
{
    public int Line { get; } = line;
}

/// <summary>A value and the line it starts on. <see cref="Value"/> is a string, long, double, bool, <see cref="TomlTable"/>
/// or List&lt;TomlValue&gt;.</summary>
public sealed record TomlValue(object Value, int Line);

public sealed class TomlTable
{
    public Dictionary<string, TomlValue> Items { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Opened by its own [header], so a second one is a mistake.</summary>
    public bool Defined { get; set; }
    /// <summary>Written as { ... }: nothing may be added to it later.</summary>
    public bool Inline { get; init; }
}

/// <summary>
/// A TOML reader that keeps the line of every value, for messages that point at the mistake. Dates are refused (nothing
/// here needs one). Two leniencies beyond TOML 1.0: keys ignore case, and an inline table may span lines and end in a
/// comma (TOML 1.1).
/// </summary>
public sealed class TomlReader
{
    readonly string _text;
    int _at, _line = 1;

    TomlReader(string text) => _text = text.Replace("\r\n", "\n").TrimStart('﻿');

    public static TomlTable Parse(string text) => new TomlReader(text).Document();

    ForgeError Error(string message) => new(message, _line);
    char Peek(int ahead = 0) => _at + ahead < _text.Length ? _text[_at + ahead] : '\0';
    bool End => _at >= _text.Length;

    char Next()
    {
        char c = _text[_at++];
        if (c == '\n') _line++;
        return c;
    }

    bool Starts(string s) => string.CompareOrdinal(_text, _at, s, 0, s.Length) == 0;

    void Skip(bool lines)
    {
        while (!End)
        {
            char c = Peek();
            if (c is ' ' or '\t' || (lines && c == '\n')) Next();
            else if (c == '#') while (!End && Peek() != '\n') Next();
            else return;
        }
    }

    void EndOfLine()
    {
        Skip(false);
        if (!End && Peek() != '\n') throw Error($"unexpected '{Peek()}' after the value (is a comma or a line break missing?)");
    }

    TomlTable Document()
    {
        var root = new TomlTable();
        var current = root;
        while (true)
        {
            Skip(true);
            if (End) return root;
            int line = _line;
            if (Peek() != '[') { Pair(current); EndOfLine(); continue; }
            Next();
            bool list = Peek() == '[';
            if (list) Next();
            var path = Key();
            if (Peek() != ']') throw Error("a [header] needs a closing ]");
            Next();
            if (list)
            {
                if (Peek() != ']') throw Error("a [[header]] needs a closing ]]");
                Next();
            }
            EndOfLine();
            current = list ? Append(root, path, line) : Open(root, path, line);
        }
    }

    static TomlTable Step(TomlTable table, string key, int line)
    {
        if (!table.Items.TryGetValue(key, out var found))
        {
            var made = new TomlTable();
            table.Items[key] = new(made, line);
            return made;
        }
        return found.Value switch
        {
            TomlTable { Inline: false } t => t,
            List<TomlValue> { Count: > 0 } l when l[^1].Value is TomlTable { Inline: false } last => last,
            _ => throw new ForgeError($"\"{key}\" already has a value (line {found.Line})", line),
        };
    }

    static TomlTable Open(TomlTable root, List<string> path, int line)
    {
        var table = root;
        foreach (string key in path) table = Step(table, key, line);
        if (table.Defined) throw new ForgeError($"[{string.Join('.', path)}] is written twice", line);
        table.Defined = true;
        return table;
    }

    static TomlTable Append(TomlTable root, List<string> path, int line)
    {
        var table = root;
        foreach (string key in path.SkipLast(1)) table = Step(table, key, line);
        if (!table.Items.TryGetValue(path[^1], out var found)) table.Items[path[^1]] = found = new(new List<TomlValue>(), line);
        if (found.Value is not List<TomlValue> list) throw new ForgeError($"\"{path[^1]}\" already has a value (line {found.Line})", line);
        var made = new TomlTable { Defined = true };
        list.Add(new(made, line));
        return made;
    }

    void Pair(TomlTable into)
    {
        int line = _line;
        var path = Key();
        if (Peek() != '=') throw Error($"expected = after \"{string.Join('.', path)}\"");
        Next();
        Skip(false);
        var value = Value();
        foreach (string key in path.SkipLast(1)) into = Step(into, key, line);
        if (!into.Items.TryAdd(path[^1], value with { Line = line })) throw new ForgeError($"\"{path[^1]}\" is given twice", line);
    }

    List<string> Key()
    {
        var path = new List<string>();
        while (true)
        {
            Skip(false);
            if (Peek() is '"' or '\'') path.Add(Text());
            else
            {
                int from = _at;
                while (char.IsAsciiLetterOrDigit(Peek()) || Peek() is '_' or '-') Next();
                if (_at == from) throw Error(End || Peek() == '\n' ? "a name is missing" : $"'{Peek()}' can't be in a name without quotes");
                path.Add(_text[from.._at]);
            }
            Skip(false);
            if (Peek() != '.') return path;
            Next();
        }
    }

    TomlValue Value()
    {
        int line = _line;
        switch (Peek())
        {
            case '"' or '\'': return new(Text(), line);
            case '[':
                {
                    Next();
                    var list = new List<TomlValue>();
                    while (true)
                    {
                        Skip(true);
                        if (Peek() == ']') { Next(); return new(list, line); }
                        if (End) throw new ForgeError("this list has no closing ]", line);
                        list.Add(Value());
                        Skip(true);
                        if (Peek() == ',') Next();
                        else if (Peek() != ']') throw Error("expected a comma or ] in the list");
                    }
                }
            case '{':
                {
                    Next();
                    var table = new TomlTable { Inline = true };
                    while (true)
                    {
                        Skip(true);
                        if (Peek() == '}') { Next(); return new(table, line); }
                        if (End) throw new ForgeError("this { has no closing }", line);
                        Pair(table);
                        Skip(true);
                        if (Peek() == ',') Next();
                        else if (Peek() != '}') throw Error("expected a comma or } in { ... }");
                    }
                }
        }
        int from = _at;
        while (!End && Peek() is not (',' or ']' or '}' or '#' or '\n' or ' ' or '\t')) Next();
        string word = _text[from.._at];
        return new(word switch
        {
            "" => throw Error("a value is missing"),
            "true" => true,
            "false" => false,
            "null" or "none" or "nil" => throw Error($"TOML has no {word}: leave the line out to keep the game's value"),
            _ => Number(word) ?? throw Error($"{word} is not a value (text needs quotes)"),
        }, line);
    }

    static object? Number(string word)
    {
        string plain = word.Replace("_", "");
        if (long.TryParse(plain, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole)) return whole;
        if (plain.StartsWith("0x", StringComparison.Ordinal)
            && long.TryParse(plain[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long hex)) return hex;
        return char.IsAsciiLetter(plain[^1]) ? null
            : double.TryParse(plain, NumberStyles.Float, CultureInfo.InvariantCulture, out double real) ? real : null;
    }

    string Text()
    {
        int line = _line;
        char quote = Next();
        bool literal = quote == '\'', block = Peek() == quote && Peek(1) == quote;
        if (block)
        {
            Next(); Next();
            if (Peek() == '\n') Next();
        }
        else if (Peek() == quote) { Next(); return ""; }
        string close = new(quote, 3);
        var text = new StringBuilder();
        while (true)
        {
            if (End || (!block && Peek() == '\n'))
                throw new ForgeError(block ? "this text has no closing " + close
                    : "this text has no closing quote (use \"\"\" ... \"\"\" for several lines)", line);
            if (block ? Starts(close) : Peek() == quote)
            {
                Next();
                if (!block) return text.ToString();
                Next(); Next();
                // Up to two quotes may stand right before the closing three.
                while (Peek() == quote) text.Append(Next());
                return text.ToString();
            }
            char c = Next();
            if (c != '\\' || literal) { text.Append(c); continue; }
            if (End) continue;
            char escape = Next();
            switch (escape)
            {
                case 'n': text.Append('\n'); break;
                case 't': text.Append('\t'); break;
                case 'r': text.Append('\r'); break;
                case 'b': text.Append('\b'); break;
                case 'f': text.Append('\f'); break;
                case '"' or '\\': text.Append(escape); break;
                case 'u' or 'U':
                    int digits = escape == 'u' ? 4 : 8;
                    if (_at + digits > _text.Length || !int.TryParse(_text.AsSpan(_at, digits), NumberStyles.AllowHexSpecifier,
                            CultureInfo.InvariantCulture, out int code) || !Rune.IsValid(code)) throw Error($"a bad \\{escape} code");
                    _at += digits;
                    text.Append(new Rune(code).ToString());
                    break;
                case '\n' or ' ' or '\t' when block:
                    while (Peek() is ' ' or '\t' or '\n') Next();
                    break;
                default: throw Error($"\\{escape} is not an escape (write \\\\ for a backslash, or use '...')");
            }
        }
    }

    /// <summary>A text as TOML writes it: several lines in """ ... """.</summary>
    public static string Quote(string text)
    {
        string escaped = text.Replace("\r", "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\t", "\\t");
        return text.Contains('\n') ? "\"\"\"\n" + escaped + "\"\"\"" : "\"" + escaped + "\"";
    }
}
