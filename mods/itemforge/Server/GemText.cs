using System.Globalization;
using System.Text.RegularExpressions;

namespace ItemForge;

/// <summary>The wording of gems: one line for all levels, with a number for each level where they differ.</summary>
public sealed partial class ModText
{
    /// <summary>A line of a gem: its words with '#' for the numbers in <see cref="Values"/>, and the stats with a number.</summary>
    public sealed record LevelLine(string Text, List<decimal[]> Values, List<string> Stats)
    {
        public string Toml => Values.Count == 0 ? TomlReader.Quote(Text)
            : $"{{ text = {TomlReader.Quote(Text)}, values = [{string.Join(", ", Values.Select(Steps.List))}] }}";
    }

    /// <summary>The lines of a gem's stats, and the stats no line holds. A line is only used when it reads back as exactly
    /// the stats' values at every level.</summary>
    /// <param name="stats">Every stat's value at each level, in the game's own order.</param>
    /// <param name="unit">The smallest step of a value: 1, or less for what quality gives.</param>
    public (List<LevelLine> Lines, List<string> Unsaid) WordLevels(IReadOnlyList<(string Stat, decimal[] Values)> stats, int top, decimal unit)
    {
        var lines = new List<LevelLine>();
        var rest = new List<string>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        var own = stats.ToDictionary(s => s.Stat, s => s.Values, StringComparer.Ordinal);
        var used = new HashSet<StatDescriptions.Description>(ReferenceEqualityComparer.Instance);
        foreach (var (stat, _) in stats)
        {
            if (done.Contains(stat)) continue;
            if (_byStat.TryGetValue(stat, out var description) && description.Stats.All(s => ReferenceEquals(_byStat[s], description))
                && (Checked(Word(description, own, top, unit, signs: own[stat].Length == 1)) ?? Checked(Word(description, own, top, unit))) is { } line)
            {
                lines.Add(line);
                used.Add(description);
                foreach (string covered in description.Stats) done.Add(covered);
                // One that changes between levels but has no number in the words.
                rest.AddRange(description.Stats.Where(s => own.TryGetValue(s, out var v) && !line.Stats.Contains(s) && v.Any(x => x != v[0])));
                continue;
            }
            done.Add(stat);
            rest.Add(stat);

            LevelLine? Checked(LevelLine? line) => line is not null
                && ReadLevels(line.Text, [.. line.Values.Select(v => new Steps(v, [.. v.Select(_ => true)]))], own, used, top, own[stat].Length, unit, out var taken, out _) is { } back
                && ReferenceEquals(taken, description)
                && back.All(b => own.TryGetValue(b.Key, out var values) ? values.SequenceEqual(b.Value) : b.Value.All(v => v == 0)) ? line : null;
        }
        return (lines, rest);
    }

    /// <summary>All of a stat's text when it is the same whatever the stat's value, so that its numbers are only words; else null.</summary>
    public string? FixedText(string stat) => _byStat.TryGetValue(stat, out var description) && description is { Stats.Count: 1, Variants: [var only] }
        && !only.Text.Contains('{') ? only.Text.Replace("\\n", "\n") : null;

    static int Whole(decimal value) => (int)Math.Clamp(value > 0 ? Math.Ceiling(value) : Math.Floor(value), int.MinValue, int.MaxValue);

    /// <param name="signs">Puts a number below 0 in the text too, which not every text reads back.</param>
    LevelLine? Word(StatDescriptions.Description description, Dictionary<string, decimal[]> own, int top, decimal unit, bool signs = false)
    {
        int levels = own.First().Value.Length;
        decimal At(int stat, int level) => own.TryGetValue(description.Stats[stat], out var v) ? v[level] : 0;
        // The wording most levels use, of those with a number for the stats that change between levels.
        var changing = Enumerable.Range(0, description.Stats.Count).Where(s => Enumerable.Range(1, levels - 1).Any(l => At(s, l) != At(s, 0))).ToList();
        var uses = Enumerable.Range(0, levels).Where(l => Enumerable.Range(0, description.Stats.Count).Any(s => At(s, l) != 0))
            .Select(l => description.Variants.FirstOrDefault(v => Holds(v, s => Whole(At(s, l))))).OfType<StatDescriptions.Variant>().ToList();
        if (uses.Count == 0) return null;
        var variant = uses.Distinct().OrderByDescending(v => changing.Count(s => Split(v, description.Stats.Count).Slots.Any(x => x.Stat == s)))
            .ThenByDescending(v => uses.Count(u => ReferenceEquals(u, v))).First();
        if (variant.Text.Contains('#') || variant.Text.Trim().Length == 0) return null;

        var values = new List<decimal[]>();
        var stats = new List<string>();
        bool good = true;
        string text = Placeholder.Replace(Numbered(variant.Text), m =>
        {
            int at = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (at >= description.Stats.Count) { good = false; return m.Value; }
            var handlers = HandlersOf(variant, at);
            decimal[] hidden = [.. Enumerable.Range(0, levels).Select(l => At(at, l))], shown = [.. hidden.Select(v => Show(handlers, v))];
            stats.Add(description.Stats[at]);
            string plus = m.Groups[2].Value.Contains('+') ? "+" : "";
            if (signs && shown[0] < 0) return Steps.Show(shown[0]);
            if (shown.All(v => v >= 0) && Steps.Short(shown, top, steps => Hidden(steps, handlers, hidden, unit, out _) is { } back && back.SequenceEqual(hidden)) is { } few)
                return plus + (few.From == few.To ? Steps.Show(few.From) : $"({Steps.Show(few.From)}-{Steps.Show(few.To)})");
            values.Add(shown);
            return plus + "#";
        });
        return good ? new(text.Replace("\\n", "\n"), values, stats) : null;
    }

    /// <summary>Text without the client's link markup.</summary>
    public static string Plain(string text) => Regex.Replace(text, @"\[([^\]|]*)(?:\|([^\]]*))?\]", m => m.Groups[2].Success ? m.Groups[2].Value : m.Groups[1].Value);

    /// <summary>The stat values that show as these numbers, or null and the first level whose number can't be.</summary>
    static decimal[]? Hidden(Steps steps, string[] handlers, decimal[]? stock, decimal unit, out (int Level, decimal Nearest) wrong)
    {
        var result = new decimal[steps.At.Length];
        wrong = default;
        for (int l = 0; l < result.Length; l++)
        {
            decimal shown = steps.At[l];
            if (steps.Exact[l] && stock is not null && Show(handlers, stock[l]) == shown) { result[l] = stock[l]; continue; }
            decimal value = shown;
            foreach (string name in handlers.Reverse())
                if (Changes.TryGetValue(name, out var c)) value = (value - c.Plus) * c.Over / c.Times;
            if (Math.Abs(value) > int.MaxValue) { wrong = (l + 1, int.MaxValue); return null; }
            result[l] = Math.Round(value / unit, MidpointRounding.AwayFromZero) * unit;
            if (steps.Exact[l] && Show(handlers, result[l]) != shown) { wrong = (l + 1, Show(handlers, result[l])); return null; }
        }
        return result;
    }

    // '#', with a sign before it as a number would have, or any number or range.
    static readonly Regex LevelNumber = new(@"(?:(?<![\w.)])[+-])?#|" + Numbers, RegexOptions.Compiled);

    /// <summary>The numbers of a line in order, '#' taking the next of <paramref name="values"/>, and its words as a key; null
    /// when there are not as many values as '#'.</summary>
    public static List<Steps>? NumbersOf(string text, List<Steps> values, int top, int levels, out string key)
    {
        int next = 0;
        var numbers = new List<Steps>();
        key = Squeeze(LevelNumber.Replace(PercentInside.Replace(text, "$1)%"), m =>
        {
            if (m.Value[^1] == '#')
            {
                if (next++ < values.Count) numbers.Add(m.Value[0] == '-' ? values[next - 1].Negated : values[next - 1]);
                return "#";
            }
            var read = m.Groups["one"].Success ? Steps.Constant(Parse(m.Groups["one"].Value), levels)
                : Steps.Even(Parse(m.Groups["a"].Value), Parse(m.Groups["b"].Value), top, levels);
            numbers.Add(m.Value[0] == '-' ? read.Negated : read);
            return "#";
        }));
        return next == values.Count ? numbers : null;
    }

    /// <summary>What a line means: each of its stats with a value for every level, or null with why not when there is more to
    /// say than that nothing reads so.</summary>
    /// <param name="stock">The gem's own stats: a number equal to what they show keeps their exact value.</param>
    /// <param name="used">Descriptions earlier lines took.</param>
    public Dictionary<string, decimal[]>? ReadLevels(string text, List<Steps> values, IReadOnlyDictionary<string, decimal[]> stock,
        ISet<StatDescriptions.Description> used, int top, int levels, decimal unit, out StatDescriptions.Description? taken, out string? why)
    {
        (taken, why) = (null, null);
        if (NumbersOf(text, values, top, levels, out string key) is not { } numbers)
        {
            why = $"it has {text.Count(c => c == '#')} # and {values.Count} lists of values";
            return null;
        }
        if (!_byKey.TryGetValue(key, out var templates)) return null;
        // The game words a stat with its first description only. The ones of the gem's own stats come before any other.
        foreach (var template in templates.Where(t => t.Slots.Count == numbers.Count && t.Description.Stats.All(s => ReferenceEquals(_byStat[s], t.Description)))
            .OrderByDescending(t => t.Description.Stats.Any(stock.ContainsKey)))
        {
            if (used.Contains(template.Description)) { why ??= "it is in this list twice"; continue; }
            bool mine = template.Description.Stats.Any(stock.ContainsKey), fits = true;
            var found = new decimal[]?[template.Description.Stats.Count];
            for (int i = 0; i < numbers.Count && fits; i++)
            {
                var slot = template.Slots[i];
                if (slot.Stat < 0) { fits = slot.Min == slot.Max && numbers[i].At.All(v => v == slot.Min); continue; }
                var steps = slot.Negative ? numbers[i].Negated : numbers[i];
                if (Hidden(steps, slot.Handlers, stock.GetValueOrDefault(template.Description.Stats[slot.Stat]), unit, out var wrong) is not { } hidden)
                {
                    why = $"{Steps.Show(steps.At[wrong.Level - 1])}{(levels > 1 ? $" at level {wrong.Level}" : "")} can't be; the nearest is {Steps.Show(wrong.Nearest)}";
                    fits = false;
                }
                else if (found[slot.Stat] is { } before && !before.SequenceEqual(hidden)) { why = "one of its numbers is there twice, with different values"; fits = false; }
                else found[slot.Stat] = hidden;
            }
            if (!fits) continue;
            var result = new Dictionary<string, decimal[]>(StringComparer.Ordinal);
            for (int s = 0; s < found.Length; s++)
            {
                string stat = template.Description.Stats[s], condition = s < template.Variant.Conditions.Count ? template.Variant.Conditions[s] : "#";
                result[stat] = found[s] ?? (mine ? stock.GetValueOrDefault(stat) ?? new decimal[levels]
                    : [.. Enumerable.Repeat((decimal)Least(condition, found.Length == 1), levels)]);
            }
            (taken, why) = (template.Description, null);
            return result;
        }
        return null;
    }

    /// <summary>A line of the game close to this text, for a message.</summary>
    public string? NearLine(string text) => Uniques.Nearest(Squeeze(LevelNumber.Replace(PercentInside.Replace(text, "$1)%"), "#")), _byKey.Keys) is { } key
        ? Placeholder.Replace(_byKey[key][0].Variant.Text.Replace("\\n", " / "), "#") : null;

    /// <summary>The descriptions of one of the client's files: its own come before those of the file it includes.</summary>
    /// <param name="read">A file's text by its name without folder and ending, or null when there is none.</param>
    /// <param name="game">stat_descriptions, which the server has itself.</param>
    /// <param name="alsoGame">Whether they come last also when the file doesn't include them.</param>
    public static ModText OfClient(string file, Func<string, string?> read, IEnumerable<string> game, bool alsoGame = false)
    {
        var lines = new List<string>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        for (string? name = file; name is not null;)
        {
            if (name == "stat_descriptions") { Add(game, known, lines); break; }
            string[] own = (read(name) ?? throw new InvalidDataException($"the client's {name} is missing")).Split('\n');
            Add(own, known, lines);
            name = own.FirstOrDefault(l => l.TrimStart('﻿').StartsWith("include ", StringComparison.Ordinal)) is { } include
                ? Path.GetFileNameWithoutExtension(include.Split('"')[1]) : alsoGame ? "stat_descriptions" : null;
        }
        return new(StatDescriptions.Parse(lines));
    }

    /// <summary>Adds the descriptions whose stats no file before has worded or said to leave out.</summary>
    static void Add(IEnumerable<string> text, HashSet<string> known, List<string> into)
    {
        var mine = new HashSet<string>(StringComparer.Ordinal);
        var block = new List<string>();
        foreach (string raw in text)
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("no_description ", StringComparison.Ordinal)) { End(); mine.Add(line[15..].Trim()); }
            else if (line.Trim() == "description" || line.StartsWith("description ", StringComparison.Ordinal)) { End(); block.Add(line); }
            else if (block.Count > 0 && line.Trim().Length > 0) block.Add(line);
        }
        End();
        known.UnionWith(mine);

        void End()
        {
            if (block.Count > 1)
            {
                string[] stats = [.. block[1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1)];
                if (!stats.Any(known.Contains)) { into.AddRange(block); mine.UnionWith(stats); }
            }
            block.Clear();
        }
    }
}
