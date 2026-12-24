using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ItemForge;

/// <summary>A stat and the values it rolls between.</summary>
public readonly record struct StatRange(string Stat, int Min, int Max);

/// <summary>
/// The game's stat descriptions read both ways: stats and their ranges as the lines an item shows ("(50-100)% increased
/// Effect of Socketed Abyss Jewels"), and such a line back into stats and ranges. A line reads back only when wording the
/// result gives the same line again, so what is written in a file is what the item shows.
/// </summary>
public sealed partial class ModText
{
    /// <summary>One number of a line: the stat whose value it is (-1: part of the wording), how it is shown.</summary>
    sealed record Slot(int Stat, decimal Min, decimal Max, string[] Handlers, bool Negative);

    /// <summary>A line's words with every number as '#', and its numbers.</summary>
    public sealed record Line(string Key, IReadOnlyList<(decimal Min, decimal Max)> Numbers);

    sealed record Template(StatDescriptions.Description Description, StatDescriptions.Variant Variant, List<Slot> Slots);

    readonly Dictionary<string, StatDescriptions.Description> _byStat = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<Template>> _byKey = new(StringComparer.Ordinal);

    public ModText(StatDescriptions descriptions)
    {
        foreach (var description in descriptions.All)
        {
            foreach (string stat in description.Stats) _byStat.TryAdd(stat, description);
            foreach (var variant in description.Variants)
            {
                var (key, slots) = Split(variant, description.Stats.Count);
                if (!_byKey.TryGetValue(key, out var list)) _byKey[key] = list = [];
                list.Add(new(description, variant, slots));
            }
        }
    }

    public bool Described(string stat) => _byStat.ContainsKey(stat);

    /// <summary>Whether the game has these words, with any numbers.</summary>
    public bool Knows(string line) => _byKey.ContainsKey(Read(line).Key);

    /// <summary>Whether a line says something about the stat when an item has these.</summary>
    public bool Says(IReadOnlyList<StatRange> stats, string stat) => _byStat.TryGetValue(stat, out var description)
        && Word([.. stats.Where(s => description.Stats.Contains(s.Stat))]).Count > 0;

    // ---- Words ----

    /// <summary>The lines an item shows for these stats.</summary>
    public List<string> Word(IReadOnlyList<StatRange> stats)
    {
        var lines = new List<string>();
        var done = new HashSet<StatDescriptions.Description>(ReferenceEqualityComparer.Instance);
        foreach (var stat in stats)
        {
            if (!_byStat.TryGetValue(stat.Stat, out var description) || !done.Add(description)) continue;
            var ranges = description.Stats.Select(id => stats.FirstOrDefault(s => s.Stat == id)).Select(s => (s.Min, s.Max)).ToArray();
            if (ranges.All(r => r is (0, 0))) continue;
            // The top roll decides the wording, then the bottom one.
            var variant = description.Variants.FirstOrDefault(v => Holds(v, i => ranges[i].Max))
                ?? description.Variants.FirstOrDefault(v => Holds(v, i => ranges[i].Min));
            if (variant is null) continue;
            string text = Placeholder.Replace(Numbered(variant.Text), m =>
            {
                int at = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (at >= ranges.Length) return m.Value;
                var handlers = HandlersOf(variant, at);
                decimal a = Show(handlers, ranges[at].Min), b = Show(handlers, ranges[at].Max);
                if (a > b) (a, b) = (b, a);
                string plus = m.Groups[2].Value.Contains('+') && a >= 0 && b > 0 ? "+" : "";
                return a == b ? plus + Number(a) : $"{plus}({Number(a)}-{Number(b)})";
            });
            lines.AddRange(text.Replace("\\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        }
        return lines;
    }

    static string Number(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    static string[] HandlersOf(StatDescriptions.Variant variant, int stat) =>
        [.. variant.Handlers.Where(h => h.Stat == stat + 1).Select(h => h.Name)];

    static bool Holds(StatDescriptions.Variant variant, Func<int, int> value)
    {
        for (int i = 0; i < variant.Conditions.Count; i++)
            if (!Meets(variant.Conditions[i], value(i))) return false;
        return true;
    }

    static bool Meets(string condition, int value)
    {
        if (condition.StartsWith('!')) return !int.TryParse(condition[1..], out int not) || value != not;
        int bar = condition.IndexOf('|');
        if (bar < 0) return !int.TryParse(condition, out int exact) || value == exact;
        return (!int.TryParse(condition[..bar], out int low) || value >= low)
            && (!int.TryParse(condition[(bar + 1)..], out int high) || value <= high);
    }

    /// <summary>"{}" placeholders with their index written out.</summary>
    static string Numbered(string text)
    {
        int next = 0;
        return Placeholder.Replace(text, m =>
        {
            int at = m.Groups[1].Length > 0 ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : next;
            next = at + 1;
            return "{" + at + m.Groups[2].Value + "}";
        });
    }

    // ---- Reads ----

    /// <summary>A line (or several, as one) reduced to its words and its numbers.</summary>
    public static Line Read(string text)
    {
        var numbers = new List<(decimal, decimal)>();
        // "(10-25%)" is how some write "(10-25)%".
        string key = NumberOrRange.Replace(PercentInside.Replace(text, "$1)%"), m =>
        {
            bool negative = m.Value[0] == '-';
            if (m.Groups["one"].Success)
            {
                decimal one = Parse(m.Groups["one"].Value) * (negative ? -1 : 1);
                numbers.Add((one, one));
            }
            else
            {
                decimal a = Parse(m.Groups["a"].Value), b = Parse(m.Groups["b"].Value);
                if (negative) (a, b) = (-a, -b);
                numbers.Add((Math.Min(a, b), Math.Max(a, b)));
            }
            return "#";
        });
        return new(Squeeze(key), numbers);
    }

    static decimal Parse(string number) => decimal.Parse(number, NumberStyles.Number, CultureInfo.InvariantCulture);

    static string Squeeze(string text) => string.Join(' ', text.Replace("\\n", " ").ToLowerInvariant()
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.') is var line && OtherWords.TryGetValue(line, out string? same) ? same : line;

    /// <summary>What players call a few effects, with the game's own words for them.</summary>
    static readonly Dictionary<string, string> OtherWords = new(StringComparer.Ordinal)
    {
        ["always deal critical strikes"] = "all hits are critical strikes", ["hits are always critical strikes"] = "all hits are critical strikes",
        ["your hits are always critical strikes"] = "all hits are critical strikes",
    };

    public static bool Same(Line a, Line b) => a.Key == b.Key && a.Numbers.SequenceEqual(b.Numbers);

    static (string Key, List<Slot> Slots) Split(StatDescriptions.Variant variant, int stats)
    {
        // A placeholder becomes a private-use letter so the number reader leaves it alone, and keeps its order.
        var slots = new List<Slot>();
        string text = Placeholder.Replace(Numbered(variant.Text.Replace("\\n", "\n")), m => ((char)(0xE000 + int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))).ToString());
        string key = PlaceholderOrNumber.Replace(text, m =>
        {
            char last = m.Value[^1];
            if (last >= 0xE000 && last < 0xF000)
                slots.Add(new(last - 0xE000, 0, 0, HandlersOf(variant, last - 0xE000), m.Value[0] == '-'));
            else
            {
                var read = Read(m.Value).Numbers;
                slots.Add(new(-1, read[0].Min, read[0].Max, [], false));
            }
            return "#";
        });
        if (slots.Any(s => s.Stat >= stats)) slots.Clear();
        return (Squeeze(key), slots);
    }

    /// <summary>Every reading of one description's text: its stats with the ranges the numbers mean. A number equal to
    /// what <paramref name="stock"/> shows keeps the stock value, which a rounded number would lose.</summary>
    public IEnumerable<List<StatRange>> Parse(Line line, Func<string, StatRange?>? stock = null)
    {
        if (!_byKey.TryGetValue(line.Key, out var templates)) yield break;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var template in templates)
        {
            if (template.Slots.Count != line.Numbers.Count) continue;
            var ranges = new StatRange?[template.Description.Stats.Count];
            bool fits = true;
            for (int i = 0; i < line.Numbers.Count && fits; i++)
            {
                var slot = template.Slots[i];
                var (min, max) = line.Numbers[i];
                if (slot.Stat < 0) { fits = slot.Min == min && slot.Max == max; continue; }
                if (slot.Negative) (min, max) = (-max, -min);
                string stat = template.Description.Stats[slot.Stat];
                StatRange read;
                if (stock?.Invoke(stat) is { } old && ShownAs(slot.Handlers, old) == (min, max)) read = old;
                else if (Hidden(slot.Handlers, min) is { } a && Hidden(slot.Handlers, max) is { } b) read = new(stat, Math.Min(a, b), Math.Max(a, b));
                else { fits = false; continue; }
                if (ranges[slot.Stat] is { } before && before != read) fits = false;
                ranges[slot.Stat] = read;
            }
            if (!fits) continue;
            // A stat the words leave out keeps the stock value when that fits, else the least its condition takes.
            for (int s = 0; s < ranges.Length; s++)
            {
                if (ranges[s] is not null) continue;
                string stat = template.Description.Stats[s], condition = s < template.Variant.Conditions.Count ? template.Variant.Conditions[s] : "#";
                if (stock?.Invoke(stat) is { } old && Meets(condition, old.Max)) ranges[s] = old;
                else { int value = Least(condition, ranges.Length == 1); ranges[s] = new(stat, value, value); }
            }
            var result = ranges.Select(r => r!.Value).ToList();
            if (Same(Read(string.Join(' ', Word(result))), line) && seen.Add(string.Join(',', result))) yield return result;
        }
    }

    /// <summary>What these stats read as, to compare with a written line.</summary>
    public Line Worded(IReadOnlyList<StatRange> ranges) => Read(string.Join(' ', Word(ranges)));

    /// <summary>A modifier's ranges with the words' numbers, or null when it can't read so.</summary>
    /// <param name="drop">Whether what the words leave out goes to 0; else they have to say all the modifier does.</param>
    public List<StatRange>? Fit(List<StatRange> stock, string words, bool drop = false)
    {
        var line = Read(words);
        if (Same(Worded(stock), line)) return stock;
        foreach (var reading in Readings(words, stat => stock.FirstOrDefault(s => s.Stat == stat) is { Stat: not null } s ? s : null))
        {
            if (!reading.Where(r => r is not { Min: 0, Max: 0 }).All(r => stock.Any(s => s.Stat == r.Stat))) continue;
            foreach (bool dropping in drop ? new[] { false, true } : [false])
            {
                var ranges = stock.Select(s => reading.FirstOrDefault(r => r.Stat == s.Stat) is { Stat: not null } r ? r
                    : dropping && Says(stock, s.Stat) ? new(s.Stat, 0, 0) : s).ToList();
                if (Same(Worded(ranges), line)) return ranges;
            }
        }
        return null;
    }

    /// <summary>Every way to read the words: each description takes one line or a few, and their stats are put together.</summary>
    public IEnumerable<List<StatRange>> Readings(string words, Func<string, StatRange?>? stock)
    {
        string[] lines = [.. words.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
        int left = 500;
        return From(0);

        IEnumerable<List<StatRange>> From(int at)
        {
            if (at == lines.Length) { yield return []; yield break; }
            for (int take = 1; take <= Math.Min(LongestDescription, lines.Length - at); take++)
                foreach (var first in Parse(Read(string.Join(' ', lines, at, take)), stock))
                    foreach (var rest in From(at + take))
                    {
                        if (left-- <= 0) yield break;
                        if (!rest.Any(r => first.Any(f => f.Stat == r.Stat))) yield return [.. first, .. rest];
                    }
        }
    }

    /// <summary>The stats that read as these lines, whatever has them now. A stat at 0 is left out.</summary>
    /// <param name="pick">Chooses between the readings of one line, or of the few that one description takes.</param>
    /// <param name="unread">The line nothing in the game reads as, when there is one.</param>
    public List<StatRange>? Compose(string words, Func<string, StatRange?>? stock, Func<List<List<StatRange>>, List<StatRange>> pick, out string? unread,
        Func<IEnumerable<ModText>>? besides = null, Action<string>? elsewhere = null)
    {
        string[] lines = [.. words.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
        var result = new List<StatRange>();
        // What these words have, which has to read as written.
        var own = new List<StatRange>();
        var ownLines = new List<string>();
        for (int at = 0, take = 0; at < lines.Length; at += take)
        {
            var readings = In(this);
            var from = this;
            if (readings.Count == 0 && besides is not null)
                foreach (var other in besides())
                    if ((readings = In(other)).Count > 0) { from = other; break; }
            if (readings.Count == 0) { unread = lines[at]; return null; }
            var picked = pick(readings);
            result.AddRange(picked);
            if (from == this) { own.AddRange(picked); ownLines.AddRange(lines[at..(at + take)]); }
            else elsewhere?.Invoke(string.Join(" / ", lines[at..(at + take)]));

            List<List<StatRange>> In(ModText text)
            {
                for (take = Math.Min(LongestDescription, lines.Length - at); take > 0; take--)
                {
                    List<List<StatRange>> found = [.. text.Parse(Read(string.Join(' ', lines, at, take)), stock).Select(r => r.Where(s => s is not { Min: 0, Max: 0 }).ToList())
                        .Where(r => r.Count > 0 && !r.Any(s => result.Any(had => had.Stat == s.Stat)))];
                    if (found.Count > 0) return found;
                }
                return [];
            }
        }
        // Two lines of one description can only be shown together its own way.
        unread = null;
        string All(IEnumerable<string> shown) => Read(string.Join(' ', shown)) is var all ? string.Join(' ', all.Key.Split(' ').Order(StringComparer.Ordinal)) + string.Join(' ', all.Numbers.Order()) : "";
        return All(Word(own)) == All(ownLines) ? result : null;
    }

    /// <summary>How many lines of an item one description can take.</summary>
    public const int LongestDescription = 4;

    static int Least(string condition, bool only)
    {
        if (condition.StartsWith('!')) return 1;
        int bar = condition.IndexOf('|');
        if (bar < 0) return int.TryParse(condition, out int exact) ? exact : only ? 1 : 0;
        if (int.TryParse(condition[..bar], out int low)) return low;
        return int.TryParse(condition[(bar + 1)..], out int high) ? Math.Min(high, only ? high : 0) : only ? 1 : 0;
    }

    static (decimal, decimal) ShownAs(string[] handlers, StatRange range)
    {
        decimal a = Show(handlers, range.Min), b = Show(handlers, range.Max);
        return a <= b ? (a, b) : (b, a);
    }

    // ---- Handlers: how stat_descriptions.txt changes a value before showing it ----

    /// <summary>value x Times / Over + Plus, shown with Digits decimals (Cut: rounded towards 0).</summary>
    sealed record Change(decimal Times = 1, decimal Over = 1, decimal Plus = 0, int Digits = 4, bool Cut = false);

    static readonly Dictionary<string, Change> Changes = new(StringComparer.Ordinal)
    {
        ["negate"] = new(-1), ["negate_and_double"] = new(-2), ["double"] = new(2), ["plus_two_hundred"] = new(Plus: 200),
        ["times_twenty"] = new(20), ["times_one_point_five"] = new(1.5m), ["30%_of_value"] = new(0.3m), ["60%_of_value"] = new(0.6m),
        ["divide_by_two_0dp"] = new(Over: 2, Digits: 0, Cut: true), ["divide_by_three"] = new(Over: 3, Digits: 2),
        ["divide_by_four"] = new(Over: 4), ["divide_by_five"] = new(Over: 5), ["divide_by_six"] = new(Over: 6, Digits: 2),
        ["divide_by_ten_0dp"] = new(Over: 10, Digits: 0), ["divide_by_ten_1dp"] = new(Over: 10, Digits: 1),
        ["divide_by_ten_1dp_if_required"] = new(Over: 10, Digits: 1), ["divide_by_twelve"] = new(Over: 12, Digits: 2),
        ["divide_by_fifteen_0dp"] = new(Over: 15, Digits: 0), ["divide_by_twenty"] = new(Over: 20),
        ["divide_by_twenty_then_double_0dp"] = new(Over: 10, Digits: 0), ["divide_by_fifty"] = new(Over: 50),
        ["divide_by_one_hundred"] = new(Over: 100), ["divide_by_one_hundred_2dp"] = new(Over: 100, Digits: 2),
        ["divide_by_one_hundred_2dp_if_required"] = new(Over: 100, Digits: 2), ["divide_by_one_hundred_and_negate"] = new(-1, 100),
        ["divide_by_one_thousand"] = new(Over: 1000), ["per_minute_to_per_second"] = new(Over: 60, Digits: 1),
        ["per_minute_to_per_second_0dp"] = new(Over: 60, Digits: 0), ["per_minute_to_per_second_1dp"] = new(Over: 60, Digits: 1),
        ["per_minute_to_per_second_2dp"] = new(Over: 60, Digits: 2), ["per_minute_to_per_second_2dp_if_required"] = new(Over: 60, Digits: 2),
        ["permyriad_per_minute_to_%_per_second"] = new(Over: 6000, Digits: 2), ["milliseconds_to_seconds"] = new(Over: 1000, Digits: 2),
        ["milliseconds_to_seconds_2dp"] = new(Over: 1000, Digits: 2), ["milliseconds_to_seconds_2dp_if_required"] = new(Over: 1000, Digits: 2),
        ["milliseconds_to_seconds_0dp"] = new(Over: 1000, Digits: 0), ["milliseconds_to_seconds_1dp"] = new(Over: 1000, Digits: 1),
        ["deciseconds_to_seconds"] = new(Over: 10), ["locations_to_metres"] = new(Over: 10), ["old_leech_percent"] = new(Over: 5),
        ["old_leech_permyriad"] = new(Over: 500),
    };

    static decimal Show(string[] handlers, decimal value)
    {
        foreach (string name in handlers)
            if (Changes.TryGetValue(name, out var c))
                value = Math.Round(value * c.Times / c.Over + c.Plus, c.Digits, c.Cut ? MidpointRounding.ToZero : MidpointRounding.AwayFromZero);
        return value;
    }

    /// <summary>The whole number shown as this, or null when none is.</summary>
    static int? Hidden(string[] handlers, decimal shown)
    {
        decimal value = shown;
        foreach (string name in handlers.Reverse())
            if (Changes.TryGetValue(name, out var c)) value = (value - c.Plus) * c.Over / c.Times;
        if (Math.Abs(value) > 1_000_000_000) return null;
        int whole = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return Show(handlers, whole) == shown ? whole : null;
    }

    // Plain Regex objects: the Gateway compiles scripts without source generators.
    const string Numbers = @"(?:(?<![\w.)\uE000-\uEFFF])[+-])?(?:\((?<a>-?\d+(?:\.\d+)?)-(?<b>-?\d+(?:\.\d+)?)\)|(?<one>\d+(?:\.\d+)?))";
    static readonly Regex Placeholder = new(@"\{(\d*)(:[^}]*)?\}", RegexOptions.Compiled);
    static readonly Regex PercentInside = new(@"(\d)%\)", RegexOptions.Compiled);
    static readonly Regex NumberOrRange = new(Numbers, RegexOptions.Compiled);
    static readonly Regex PlaceholderOrNumber = new(@"(?:(?<![\w.)\uE000-\uEFFF])[+-])?[\uE000-\uEFFF]|" + Numbers, RegexOptions.Compiled);
}
