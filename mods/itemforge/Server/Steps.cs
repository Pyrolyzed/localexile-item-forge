using System.Globalization;
using System.Text.RegularExpressions;

namespace ItemForge;

/// <summary>One number of a gem at each of its levels. <see cref="Exact"/>: written as such, so it must be one the game can
/// hold; the others lie between written ones and are rounded.</summary>
public sealed record Steps(decimal[] At, bool[] Exact)
{
    static readonly Regex Range = new(@"^\(?\s*(-?\d+(?:\.\d+)?)\s*-\s*(-?\d+(?:\.\d+)?)\s*\)?$", RegexOptions.Compiled);

    public static Steps Constant(decimal value, int levels) => new([.. Enumerable.Repeat(value, levels)], [.. Enumerable.Repeat(true, levels)]);

    /// <summary>Even steps from level 1 to <paramref name="top"/>, the highest level the gem has by itself, going on at the same
    /// pace above it, but not below 0.</summary>
    public static Steps Even(decimal from, decimal to, int top, int levels) => from == to || top < 2 ? Constant(from, levels)
        : new([.. Enumerable.Range(0, levels).Select(i => from + (to - from) * i / (top - 1)).Select(v => from >= 0 && to >= 0 ? Math.Max(0, v) : v)], [.. Enumerable.Range(0, levels).Select(i => i == 0 || i == top - 1)]);

    public Steps Negated => new([.. At.Select(v => -v)], Exact);

    /// <summary>A number, "(5-20)", a list with one number for each level, or { 1 = 5, 20 = 30 }: numbers at some levels.</summary>
    public static Steps Read(TomlValue value, string name, int top, int levels)
    {
        switch (value.Value)
        {
            case long or double: return Constant(Number(value, name), levels);
            case string text when Range.Match(text.Trim()) is { Success: true } m:
                if (top < 2) throw new ForgeError($"{name} can't go from one number to another here: " + (levels < 2 ? "it has a single value" : "give a list with a number for each level"), value.Line);
                return Even(Parse(m.Groups[1].Value), Parse(m.Groups[2].Value), top, levels);
            case List<TomlValue> list:
                {
                    decimal[] given = [.. list.Select(v => Number(v, name))];
                    if (given.Length == levels) return new(given, [.. Enumerable.Repeat(true, levels)]);
                    if (given.Length != top || top < 2)
                        throw new ForgeError($"{name} has {given.Length} numbers, but there are {(top < 2 ? levels : top)} levels" + (top > 1 && levels > top ? $" ({levels} with the ones modifiers add)" : ""), value.Line);
                    decimal pace = given[^1] - given[^2];
                    return new([.. given, .. Enumerable.Range(1, levels - top).Select(i => given[^1] + pace * i)], [.. Enumerable.Range(0, levels).Select(i => i < top)]);
                }
            case TomlTable { Items.Count: > 0 } points when top > 1:
                {
                    var at = new SortedDictionary<int, decimal>();
                    foreach (var (key, number) in points.Items)
                        at[int.TryParse(key, out int level) && level >= 1 && level <= levels ? level
                            : throw new ForgeError($"{name}: \"{key}\" is not a level from 1 to {levels}", number.Line)] = Number(number, name);
                    var all = new decimal[levels];
                    for (int level = 1; level <= levels; level++)
                    {
                        int before = at.Keys.LastOrDefault(k => k <= level), after = at.Keys.FirstOrDefault(k => k >= level);
                        all[level - 1] = before == 0 ? at[after] : after == 0 || after == before ? at[before]
                            : at[before] + (at[after] - at[before]) * (level - before) / (after - before);
                    }
                    return new(all, [.. Enumerable.Range(1, levels).Select(at.ContainsKey)]);
                }
        }
        throw new ForgeError($"{name} is a number, \"(5-20)\", a list with a number for each level, or {{ 1 = 5, 20 = 30 }}", value.Line);
    }

    static decimal Number(TomlValue value, string name) => value.Value switch
    {
        long n => n,
        double d when Math.Abs(d) < 1e12 => (decimal)d,
        _ => throw new ForgeError($"{name} needs numbers", value.Line),
    };

    public static decimal Parse(string number) => decimal.Parse(number, NumberStyles.Number, CultureInfo.InvariantCulture);

    public static string Show(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>The first and last number when they alone say it all, else null: only a list does.
    /// <paramref name="same"/>: whether steps give the values the gem has.</summary>
    public static (decimal From, decimal To)? Short(decimal[] shown, int top, Func<Steps, bool> same)
    {
        if (shown.All(v => v == shown[0]) && same(Constant(shown[0], shown.Length))) return (shown[0], shown[0]);
        return top >= 2 && top <= shown.Length && shown[0] >= 0 && shown[0] != shown[top - 1] && shown[top - 1] >= 0
            && same(Even(shown[0], shown[top - 1], top, shown.Length)) ? (shown[0], shown[top - 1]) : null;
    }

    public static string List(decimal[] shown) => $"[{string.Join(", ", shown.Select(Show))}]";
}
