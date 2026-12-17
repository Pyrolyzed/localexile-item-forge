using System.Text.RegularExpressions;

namespace ItemForge;

/// <summary>Reads the two fields that say what a gem or passive does: lines as the game words them, and stats by name.</summary>
static class StatReader
{
    static readonly Regex Range = new(@"\(-?\d+(\.\d+)?%?--?\d+(\.\d+)?%?\)", RegexOptions.Compiled);

    /// <summary>Every stat with the value the entry wants at each level; the stock ones where it says nothing.</summary>
    public static Dictionary<string, decimal[]> Read(ModText text, List<(string Stat, decimal[] Values)> stock, int levels, int top, decimal unit,
        IReadOnlyDictionary<string, int> statRows, string shownAs, string restAs, Action<string, Action<TomlValue>> field, List<ForgeError> errors)
    {
        var into = stock.ToDictionary(s => s.Stat, s => s.Values, StringComparer.Ordinal);
        var own = stock.Where(s => s.Values.Any(v => v != 0)).ToDictionary(s => s.Stat, s => s.Values, StringComparer.Ordinal);
        field(shownAs, v =>
        {
            if (v.Value is not List<TomlValue> list) throw new ForgeError($"{shownAs} needs a list: [ \"...\", \"...\" ]", v.Line);
            // Every line there is goes, then the written ones come. What no line says stays.
            var (_, rest) = text.WordLevels([.. stock.Where(s => own.ContainsKey(s.Stat))], top, unit);
            foreach (string stat in own.Keys.Except(rest)) into[stat] = new decimal[levels];
            var used = new HashSet<StatDescriptions.Description>(ReferenceEqualityComparer.Instance);
            foreach (var item in list)
                try
                {
                    var (words, values) = Gems.Line(item, shownAs, levels, top);
                    if (levels < 2 && Range.IsMatch(words)) throw new ForgeError($"\"{words.Replace("\n", " / ")}\" can't roll: it needs one number, not a range", item.Line);
                    if (text.ReadLevels(words, values, own, used, top, levels, unit, out var taken, out string? why) is not { } read)
                        throw new ForgeError($"no effect in the game reads \"{words.Replace("\n", " / ")}\"" + (why is not null ? ": " + why
                            : text.NearLine(words) is { } near ? $" (did you mean \"{near}\"?)" : ""), item.Line);
                    used.Add(taken!);
                    foreach (var (stat, at) in read)
                        if (!rest.Contains(stat)) into[stat] = at;
                }
                catch (ForgeError e) { errors.Add(e); }
        });
        field(restAs, v =>
        {
            if (v.Value is not TomlTable table) throw new ForgeError($"{restAs} is written {{ name_of_the_stat = 5, }}", v.Line);
            foreach (var (stat, value) in table.Items)
                try
                {
                    if (!statRows.ContainsKey(stat)) throw new ForgeError($"there is no stat \"{stat}\"{Uniques.Near(stat, statRows.Keys)}", value.Line);
                    var steps = Steps.Read(value, stat, top, levels);
                    into[stat] = [.. steps.At.Select((n, i) => Gems.ToTable(n / unit, steps.Exact[i], i + 1, stat, value.Line) * unit)];
                }
                catch (ForgeError e) { errors.Add(e); }
        });
        return into;
    }
}
