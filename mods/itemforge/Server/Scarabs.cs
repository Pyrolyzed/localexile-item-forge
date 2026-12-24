using System.Text;
using GameServer.Core;

namespace ItemForge;

/// <summary>Writes the scarabs and other fragments of the map device as TOML and turns edited TOML back into rows of the game's tables.</summary>
public sealed class Scarabs
{
    const string Items = "BaseItemTypes", Table = "MapFragmentMods";

    /// <summary>Stands in the changed cells for how much oftener a scarab drops, which is in none of the game's tables.</summary>
    public const string Drops = "drops", Weight = "Weight";

    public static readonly string[] Fields = ["name", "effects", "stats", "limit", "area_level", "drop_weight"];

    sealed record Scarab(string Key, string Id, string Name, int Row, int Base, List<Modifiers.Entry> Mods);

    readonly ClientTable _table = ClientTables.Table(Table);
    readonly Dictionary<string, Scarab> _scarabs = new(StringComparer.OrdinalIgnoreCase);
    readonly Modifiers _modifiers;
    readonly Slots _slots;
    readonly ILookup<int, Scarab> _having;
    Dictionary<string, int>? _uses;

    public IReadOnlyCollection<string> Keys => _scarabs.Keys;

    public Scarabs(Modifiers modifiers, Slots slots)
    {
        (_modifiers, _slots) = (modifiers, slots);
        var bases = ClientTables.Table(Items);
        foreach (var row in _table)
        {
            if (row.IntOrNull("BaseItemTypesKey") is not { } at) continue;
            string id = bases[at].Text("Id") ?? "", name = bases[at].Text("Name") ?? "";
            if (name.Length == 0 || name.StartsWith('[')) continue;
            string key = Uniques.Snake(name);
            if (_scarabs.ContainsKey(key)) key += "_" + Uniques.Snake(id[(id.LastIndexOf('/') + 1)..]);
            _scarabs.TryAdd(key, new(key, id, name, row.Index, at, [.. row.Ints("ModsKeys").Select(modifiers.At).OfType<Modifiers.Entry>()]));
        }
        _having = _scarabs.Values.SelectMany(s => s.Mods.Select(m => (Mod: m.Row, Scarab: s))).ToLookup(m => m.Mod, m => m.Scarab);
    }

    static bool IsScarab(Scarab made) => made.Id.StartsWith("Metadata/Items/Scarabs/", StringComparison.Ordinal);

    List<StatRange> StatsOf(Scarab made) => [.. made.Mods.SelectMany(m => _modifiers.StatsOf(m.Row))];

    // ---- Writing ----

    public Dictionary<string, string> Write() => new()
    {
        ["scarabs.toml"] = Write(_scarabs.Values.Where(IsScarab)),
        ["fragments.toml"] = Write(_scarabs.Values.Where(s => !IsScarab(s))),
    };

    string Write(IEnumerable<Scarab> scarabs)
    {
        var text = new StringBuilder("# Written by Item Forge: changes here are lost. To change a scarab or fragment, copy its [header] and the lines to change\n"
            + "# into a .toml file in the edits folder. Lines left out stay as the game has them. limit is how many of it a map takes,\n"
            + "# area_level the least level of the map. drop_weight = 2 makes monsters drop it twice as often, 0 never.\n");
        foreach (var made in scarabs.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            var row = _table[made.Row];
            text.Append($"\n[scarabs.{made.Key}]\n");
            if (made.Mods.Count > 0) text.Append($"# Its modifier{(made.Mods.Count > 1 ? "s" : "")}: {string.Join(", ", made.Mods.Select(m => m.Id))}\n");
            text.Append($"name = {TomlReader.Quote(made.Name)}\n");
            if (made.Mods.Count > 0) text.Append(Modifiers.WriteStats(StatsOf(made), _modifiers.TextOf(made.Mods[0])));
            text.Append($"limit = {Math.Max(1, row.IntOrNull("MapFragmentLimit") ?? 1)}\narea_level = {row.IntOrNull("MinAreaLevel") ?? 1}\n");
            if (IsScarab(made)) text.Append("drop_weight = 1\n");
        }
        return text.ToString();
    }

    // ---- Reading ----

    public ForgedRows? Read(string key, TomlTable fields, int line, List<ForgeError> errors)
    {
        if (!_scarabs.TryGetValue(key, out var made))
        {
            errors.Add(new($"there is no scarab or fragment \"{key}\"{Uniques.Near(key, _scarabs.Keys)}", line));
            return null;
        }
        int before = errors.Count;
        var row = _table[made.Row];
        var cells = new SortedDictionary<(string Table, int Row), Dictionary<string, object>>();
        void Set(string table, int at, string column, object value) =>
            (cells.TryGetValue((table, at), out var of) ? of : cells[(table, at)] = new(StringComparer.Ordinal))[column] = value;
        void Field(string name, Action<TomlValue> read)
        {
            if (!fields.Items.TryGetValue(name, out var value)) return;
            try { read(value); } catch (ForgeError e) { errors.Add(e); }
        }

        foreach (var (name, value) in fields.Items)
            if (!Fields.Contains(name, StringComparer.OrdinalIgnoreCase))
                errors.Add(new($"\"{name}\" is not something a scarab has{Uniques.Near(name, Fields)}", value.Line));
        Field("name", v =>
        {
            if (v.Value is not string name || name.Trim().Length == 0 || name.Contains('\n')) throw new ForgeError("name is a text on one line", v.Line);
            if (name != made.Name) Set(Items, made.Base, "Name", name);
        });
        Field("limit", v => { if (Uniques.Whole(v, "limit", 1, 100) is var limit && limit != Math.Max(1, row.IntOrNull("MapFragmentLimit") ?? 1)) Set(Table, made.Row, "MapFragmentLimit", (long)limit); });
        Field("area_level", v => { if (Uniques.Whole(v, "area_level", 0, 100) is var level && level != (row.IntOrNull("MinAreaLevel") ?? 1)) Set(Table, made.Row, "MinAreaLevel", (long)level); });
        Field("drop_weight", v =>
        {
            double weight = v.Value switch { long whole => whole, double real => real, _ => -1 };
            if (!(weight >= 0 && weight <= 1_000_000)) throw new ForgeError("drop_weight is how many times as often it drops: 0 to 1000000, and 1 as in the game", v.Line);
            if (!IsScarab(made)) throw new ForgeError($"{made.Name} is no scarab, and only scarabs have a drop_weight here", v.Line);
            if (weight != 1) Set(Drops, made.Base, Weight, weight);
        });
        var warnings = new List<string>();
        if (made.Mods.Count == 0)
            foreach (string name in new[] { "effects", "stats" }) Field(name, v => throw new ForgeError($"{made.Name} has no effects, and can't get any", v.Line));
        else
        {
            var stock = StatsOf(made);
            // What the other scarabs do says which of a few stats with the same words the server has for maps.
            _uses ??= _scarabs.Values.SelectMany(StatsOf).GroupBy(s => s.Stat).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            int bad = errors.Count;
            var now = Modifiers.ReadStats(stock, _modifiers.TextOf(made.Mods[0]), rolls: false, Field, errors, new(_slots, stock.Select(s => s.Stat), _uses, local: false, made.Key, warnings), 2 * Slots.Most,
                () => _modifiers.Besides(made.Mods[0]));
            int from = 0;
            if (errors.Count > bad) { }
            else if (!Modifiers.SameStats(stock, now))
            {
                var parts = now.Where(s => s is not { Min: 0, Max: 0 }).Chunk(Slots.Most).DefaultIfEmpty([]).ToList();
                try
                {
                    Set(Table, made.Row, "ModsKeys", parts.Select((p, i) => (long)_slots.RowOf(_slots.Take($"scarabs.{made.Key}", p, made.Mods[0].Domain, made.Mods[Math.Min(i, made.Mods.Count - 1)].Id,
                        replaces: false, beyond: false, line))).ToArray());
                }
                catch (ForgeError e) { errors.Add(e); }
            }
            else foreach (var mod in made.Mods)
            {
                int count = _modifiers.StatsOf(mod.Row).Count;
                var changed = Modifiers.RangeCells(ClientTables.Table(DatTable.Mods.Name)[mod.Row], stock.GetRange(from, count), now.GetRange(from, count));
                foreach (var (column, value) in changed) Set(DatTable.Mods.Name, mod.Row, column, value);
                from += count;
                var others = _having[mod.Row].Where(s => s != made).Select(s => s.Name).ToList();
                if (changed.Count > 0 && others.Count > 0) warnings.Add($"{made.Key}: its modifier {mod.Id} is changed for {string.Join(", ", others)} too");
            }
        }
        if (errors.Count > before) return null;
        var result = new ForgedRows(made.Key, cells);
        result.Warnings.AddRange(warnings);
        return result;
    }
}
