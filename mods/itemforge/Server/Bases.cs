using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GameServer.Core;

namespace ItemForge;

/// <summary>
/// Writes the base items characters wear, use or socket as TOML and turns edited TOML back into rows of the game's tables:
/// what they need, their defences, damage, charges and effects, and their implicit modifiers.
/// </summary>
public sealed class Bases
{
    const string Items = "BaseItemTypes", Implicits = "Implicit_ModsKeys", Buffs = "BuffStatValues";

    /// <summary>One number of a base, or two when it has what it rolls between: (the table's value / Per) is what a file shows.</summary>
    /// <param name="Also">Ruthless has the number in a column of its own.</param>
    sealed record NumberField(string Name, string Table, string Column, string? MaxColumn = null, decimal Per = 1, int Least = 0, int Most = 1_000_000, string? Also = null);

    static readonly NumberField[] NumberFields =
    [
        new("level", Items, "DropLevel", Least: 1, Most: 100),
        new("str_requirement", "ComponentAttributeRequirements", "ReqStr", Most: 10_000), new("dex_requirement", "ComponentAttributeRequirements", "ReqDex", Most: 10_000),
        new("int_requirement", "ComponentAttributeRequirements", "ReqInt", Most: 10_000),
        new("armour", "ArmourTypes", "ArmourMin", "ArmourMax"), new("evasion", "ArmourTypes", "EvasionMin", "EvasionMax"),
        new("energy_shield", "ArmourTypes", "EnergyShieldMin", "EnergyShieldMax"), new("ward", "ArmourTypes", "WardMin", "WardMax"),
        new("block", "ShieldTypes", "Block", Most: 100),
        new("physical_damage", "WeaponTypes", "DamageMin", "DamageMax"), new("critical_chance", "WeaponTypes", "Critical", Per: 100, Most: 10_000),
        new(Speed, "WeaponTypes", "Speed"), new("range", "WeaponTypes", "RangeMax", Least: 1, Most: 1000),
        new("life", "Flasks", "LifePerUse"), new("mana", "Flasks", "ManaPerUse"),
        new("duration", "Flasks", "RecoveryTime", Per: 10, Least: 1, Most: 36_000, Also: "RecoveryTime2"),
        new("charges_per_use", "ComponentCharges", "PerCharge", Least: 1, Most: 1000, Also: "PerCharge2"),
        new("max_charges", "ComponentCharges", "MaxCharges", Least: 1, Most: 1000, Also: "MaxCharges2"),
        new("toxicity_interval", "Tinctures", "DebuffInterval", Per: 1000, Least: 50, Most: 3_600_000),
        new("cooldown", "Tinctures", "Cooldown", Per: 1000, Least: 100, Most: 3_600_000),
    ];

    const string Speed = "attacks_per_second";

    public static readonly string[] Fields = ["name", .. NumberFields.Select(n => n.Name), "effects", "stats", "implicits"];

    static readonly Regex Range = new(@"^\(?\s*(\d+)\s*-\s*(\d+)\s*\)?$", RegexOptions.Compiled);

    sealed record Base(string Key, string Id, string Name, int Row, string Class, IReadOnlyDictionary<string, int> Rows)
    {
        public string Tags { get; init; } = "";
    }

    readonly ClientTable _table = ClientTables.Table(Items);
    readonly Dictionary<string, Base> _bases = new(StringComparer.OrdinalIgnoreCase), _byId = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<string>> _sameName = new(StringComparer.OrdinalIgnoreCase);
    readonly Modifiers _modifiers;
    readonly ModText _text;
    /// <summary>What each utility flask's buff gives: stats with the flask's own values, and flags, which are there or not.</summary>
    readonly Dictionary<int, (int Buff, string[] Stats, string[] Flags)> _buffs = [];
    readonly HashSet<string> _flags = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _buffUses = new(StringComparer.Ordinal);
    readonly Slots _slots;
    readonly Dictionary<int, List<Base>> _having = [];
    Dictionary<(int Domain, string Words), List<Modifiers.Entry>>? _implicitsByWords;

    public IReadOnlyCollection<string> Keys => _bases.Keys;

    /// <param name="types">The server's base items, for the tags that modifiers' weights go by.</param>
    public Bases(ItemCatalog types, Modifiers modifiers, ModText text, Slots slots)
    {
        (_modifiers, _text, _slots) = (modifiers, text, slots);
        string[] classes = [.. ClientTables.Table("ItemClasses").Select(r => r.Text("Id") ?? "")];
        var rows = new Dictionary<int, Dictionary<string, int>>();
        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _table) ids.TryAdd(row.Text("Id") ?? "", row.Index);
        foreach (string table in DatTable.Bases.Select(t => t.Name).Where(t => t != "MapFragmentMods"))
            foreach (var row in ClientTables.Table(table))
                if (BaseRow(row, ids) is { } of)
                {
                    if (!rows.TryGetValue(of, out var known)) rows[of] = known = new() { [Items] = of };
                    known.TryAdd(table, row.Index);
                }
        var stats = ClientTables.Table("Stats");
        var buffs = ClientTables.Table("BuffDefinitions");
        foreach (var row in ClientTables.Table("Flasks"))
            if (row.IntOrNull("BuffDefinitionsKey") is { } buff)
            {
                string[] Named(string column) => [.. buffs[buff].Ints(column).Select(s => stats[s].Text("Id") ?? "")];
                var gives = _buffs[row.Index] = (buff, Named("StatsKeys"), Named("GrantedFlags"));
                _flags.UnionWith(gives.Flags);
                foreach (string stat in gives.Stats.Concat(gives.Flags)) _buffUses[stat] = _buffUses.GetValueOrDefault(stat) + 1;
            }

        var found = new List<Base>();
        foreach (var row in _table)
        {
            string id = row.Text("Id") ?? "", name = row.Text("Name") ?? "", of = classes[row.Int("ItemClassesKey")];
            if (id.Length == 0 || name.Length == 0 || name.StartsWith('[') || id.Contains("Royale", StringComparison.Ordinal)) continue;
            if (!rows.ContainsKey(row.Index) && !(Worn.Contains(of) && Modifiers.IsItemDomain(row.Int("ModDomain")))) continue;
            found.Add(new("", id, name, row.Index, of, rows.GetValueOrDefault(row.Index) ?? new() { [Items] = row.Index })
            { Tags = types.Row(row.Index) is { } type ? string.Join(", ", type.Tags.Order(StringComparer.Ordinal)) : "" });
        }
        foreach (var same in found.GroupBy(b => Uniques.Snake(b.Name)))
        {
            // Some have several versions of one name, told apart by the end of the id: two_stone_ring_ring12.
            bool alone = same.Count() == 1;
            foreach (var made in same)
            {
                string key = alone ? same.Key : $"{same.Key}_{Uniques.Snake(made.Id[(made.Id.LastIndexOf('/') + 1)..])}";
                if (_bases.ContainsKey(key)) key = made.Id;
                var named = made with { Key = key };
                _bases[key] = _byId[made.Id] = named;
                if (!alone) (_sameName.TryGetValue(same.Key, out var list) ? list : _sameName[same.Key] = []).Add(key);
                foreach (int mod in _table[made.Row].Ints(Implicits)) (_having.TryGetValue(mod, out var have) ? have : _having[mod] = []).Add(named);
            }
        }
    }

    static readonly string[] Worn = ["Ring", "Amulet", "Belt", "Quiver", "Trinket", "Jewel", "AbyssJewel", "Tincture", "AnimalCharm", "SentinelDrone", "RemovedItem",
        "HeistEquipmentWeapon", "HeistEquipmentTool", "HeistEquipmentUtility", "HeistEquipmentReward"];

    /// <summary>The base item a row of another table is about: they name it by its row or by its id.</summary>
    public static int? BaseRow(ClientRow row, IReadOnlyDictionary<string, int> ids) => row.Table.Name switch
    {
        Items => row.Index,
        "ComponentAttributeRequirements" or "ComponentCharges" => ids.TryGetValue(row.Text("BaseItemTypesKey") ?? "", out int at) ? at : null,
        "Tinctures" => row.IntOrNull("BaseItem"),
        _ => row.IntOrNull("BaseItemTypesKey"),
    };

    /// <summary>Every implicit modifier of a base item with the base's name.</summary>
    public static IEnumerable<(string Mod, string On)> AllImplicits()
    {
        var mods = ClientTables.Table(DatTable.Mods.Name);
        foreach (var row in ClientTables.Table(Items))
            if (row.Text("Name") is { Length: > 0 } name && !(row.Text("Id") ?? "").Contains("Royale", StringComparison.Ordinal))
                foreach (int mod in row.Ints(Implicits)) yield return (mods[mod].Text("Id") ?? "", name);
    }

    ClientRow RowOf(Base made, string table) => ClientTables.Table(table)[made.Rows[table]];

    // ---- Writing ----

    /// <summary>The reference files: name and text.</summary>
    public Dictionary<string, string> Write()
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in _bases.Values.GroupBy(b => KeyOfClass(b.Class)))
        {
            var text = new StringBuilder("# Written by Item Forge: changes here are lost. To change a base item, copy its [header] and the lines to change\n"
                + "# into a .toml file in the edits folder. Lines left out stay as the game has them. [10, 20] is what a number rolls between.\n");
            foreach (var made in group.OrderBy(b => b.Row)) text.Append('\n').Append(Write(made));
            files[group.Key + ".toml"] = text.ToString();
        }
        return files;
    }

    static readonly Regex Spaced = new("(?<=[a-z])[A-Z]", RegexOptions.Compiled);

    /// <summary>What a type of items is called in the files: AbyssJewel is abyss_jewel.</summary>
    internal static string KeyOfClass(string itemClass) => Uniques.Snake(Spaced.Replace(itemClass, " $0"));

    string Write(Base made)
    {
        string header = made.Key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? made.Key : TomlReader.Quote(made.Key);
        var text = new StringBuilder($"[bases.{header}]\n# The game's id: {made.Id}\n");
        if (made.Tags.Length > 0) text.Append($"# Its tags, which weights of modifiers go by: {made.Tags}\n");
        text.Append($"name = {TomlReader.Quote(made.Name)}\n");
        foreach (var field in NumberFields)
            if (Shown(made, field) is { } shown && (shown != (0, 0) || field.Table is Items or "ShieldTypes" or "ComponentAttributeRequirements"))
                text.Append($"{field.Name} = {(field.MaxColumn is null || shown.Min == shown.Max ? Steps.Show(shown.Min) : $"[{Steps.Show(shown.Min)}, {Steps.Show(shown.Max)}]")}\n");
        if (EffectsOf(made) is { Count: > 0 } effects) text.Append(Modifiers.WriteStats(effects, _text));
        var mods = _table[made.Row].Ints(Implicits).Select(_modifiers.At).OfType<Modifiers.Entry>().ToList();
        if (mods.Count > 0)
        {
            var words = mods.Select(m => (Mod: m, Lines: string.Join("\n", _modifiers.TextOf(m).Word(_modifiers.StatsOf(m.Row))))).ToList();
            text.Append($"# Its implicit modifiers: {string.Join(", ", mods.Select(m => m.Id + (_having[m.Row].Count > 1 ? $" (on {_having[m.Row].Count} bases)" : "")))}\n");
            string[] entries = [.. words.Select(w => w.Lines.Length > 0 ? TomlReader.Quote(w.Lines) : $"{{ id = {TomlReader.Quote(w.Mod.Id)} }}")];
            text.Append(entries.Length == 1 ? $"implicits = [{entries[0]}]\n" : $"implicits = [\n{string.Concat(entries.Select(e => $"\t{e},\n"))}]\n");
        }
        return text.ToString();
    }

    /// <summary>What a file says for the field, or null when this base has no such number.</summary>
    static (decimal Min, decimal Max)? Shown(Base made, NumberField field)
    {
        if (!made.Rows.TryGetValue(field.Table, out int at)) return null;
        var row = ClientTables.Table(field.Table)[at];
        // The numbers of a life or mana flask are not those of a utility flask.
        if (field.Name is "life" or "mana" && row.Int("LifePerUse") + row.Int("ManaPerUse") == 0) return null;
        int min = row.Int(field.Column), max = field.MaxColumn is { } column ? row.Int(column) : min;
        return field.Name == Speed ? (PerSecond(min), PerSecond(min)) : (Math.Min(min, max) / field.Per, Math.Max(min, max) / field.Per);
    }

    static decimal PerSecond(int milliseconds) => milliseconds <= 0 ? 0 : Math.Round(1000m / milliseconds, 2, MidpointRounding.AwayFromZero);

    /// <summary>What a utility flask gives while it lasts.</summary>
    List<StatRange> EffectsOf(Base made)
    {
        if (!made.Rows.TryGetValue("Flasks", out int at) || !_buffs.TryGetValue(at, out var buff)) return [];
        return [.. buff.Stats.Zip(ClientTables.Table("Flasks")[at].Ints(Buffs), (stat, value) => new StatRange(stat, value, value)), .. buff.Flags.Select(f => new StatRange(f, 1, 1))];
    }

    // ---- Reading ----

    public ForgedRows? Read(string key, TomlTable fields, int line, List<ForgeError> errors)
    {
        if (!_bases.TryGetValue(key, out var made) && !_byId.TryGetValue(key, out made))
        {
            errors.Add(new(_sameName.TryGetValue(key, out var versions) ? $"there are several versions of \"{key}\": {string.Join(", ", versions)}"
                : $"there is no base item \"{key}\" that can be changed: the ones in ../reference/bases can{Uniques.Near(key, _bases.Keys)}", line));
            return null;
        }
        int before = errors.Count;
        var cells = new SortedDictionary<(string Table, int Row), Dictionary<string, object>>();
        var warnings = new List<string>();
        void Set(string table, int row, string column, object value) =>
            (cells.TryGetValue((table, row), out var of) ? of : cells[(table, row)] = new(StringComparer.Ordinal))[column] = value;
        void Field(string name, Action<TomlValue> read)
        {
            if (!fields.Items.TryGetValue(name, out var value)) return;
            try { read(value); } catch (ForgeError e) { errors.Add(e); }
        }

        foreach (var (name, value) in fields.Items)
            if (!Fields.Contains(name, StringComparer.OrdinalIgnoreCase))
                errors.Add(new($"\"{name}\" is not something a base item has{Uniques.Near(name, Fields)}", value.Line));
        Field("name", v =>
        {
            if (v.Value is not string name || name.Trim().Length == 0 || name.Contains('\n')) throw new ForgeError("name is a text on one line", v.Line);
            if (name != made.Name) Set(Items, made.Row, "Name", name);
        });
        foreach (var field in NumberFields)
            Field(field.Name, v =>
            {
                if (Shown(made, field) is not { } stock) throw new ForgeError($"{made.Name} has no {field.Name} of its own{(field.Table == "ArmourTypes" ? ": an implicit can give it some" : "")}", v.Line);
                var wanted = Two(v, field);
                if (wanted == stock) return;
                long min = ToTable(wanted.Min), max = ToTable(wanted.Max);
                Set(field.Table, made.Rows[field.Table], field.Column, min);
                if (field.MaxColumn is { } column) Set(field.Table, made.Rows[field.Table], column, max);
                if (field.Also is { } also) Set(field.Table, made.Rows[field.Table], also, min);

                long ToTable(decimal shown)
                {
                    decimal value = field.Name != Speed ? shown * field.Per : shown > 0 ? Math.Round(1000 / shown, MidpointRounding.AwayFromZero)
                        : throw new ForgeError($"{Speed} is more than 0", v.Line);
                    if (value != Math.Floor(value)) throw new ForgeError($"{field.Name} can't be {Steps.Show(shown)}: the game counts it in steps of {Steps.Show(1 / field.Per)}", v.Line);
                    return value < field.Least || value > field.Most || (field.Name == Speed && value is < 20 or > 60_000)
                        ? throw new ForgeError(field.Name == Speed ? $"{Speed} is from 0.02 to 50" : $"{field.Name} is from {Steps.Show(field.Least / field.Per)} to {Steps.Show(field.Most / field.Per)}", v.Line) : (long)value;
                }
            });
        Together("Flasks", "LifePerUse", "ManaPerUse", (life, mana) => life + mana > 0 || Shown(made, NumberFields.First(f => f.Name == "life")) is null, "a flask has to recover life or mana");
        Together("ComponentCharges", "PerCharge", "MaxCharges", (use, max) => use <= max, "charges_per_use is more than max_charges");

        var effects = EffectsOf(made);
        if (effects.Count == 0)
            foreach (string name in new[] { "effects", "stats" })
                Field(name, v => throw new ForgeError($"{name} are what a utility flask gives while it lasts; what {made.Name} does is in implicits", v.Line));
        else
        {
            int bad = errors.Count;
            var now = Modifiers.ReadStats(effects, _text, rolls: false, Field, errors, new(_slots, effects.Select(s => s.Stat), _buffUses, local: false, made.Key, warnings));
            int flask = made.Rows["Flasks"];
            var buff = _buffs[flask];
            if (errors.Count == bad && !now.SequenceEqual(effects))
            {
                bool numbers = Modifiers.SameStats(effects, now) && now.Skip(buff.Stats.Length).All(s => s.Min != 0);
                if (!numbers)
                {
                    var stats = now.Where(s => !_flags.Contains(s.Stat) && s.Min != 0).ToList();
                    long[] rows = [.. stats.Select(s => (long)_slots.StatRows[s.Stat])];
                    Set(DatTable.Buffs.Name, buff.Buff, "StatsKeys", rows);
                    Set(DatTable.Buffs.Name, buff.Buff, "GrantedStats", rows);
                    Set(DatTable.Buffs.Name, buff.Buff, "GrantedFlags", now.Where(s => _flags.Contains(s.Stat) && s.Min != 0).Select(s => (long)_slots.StatRows[s.Stat]).ToArray());
                    foreach (string column in new[] { Buffs, Buffs + "2" }) Set("Flasks", flask, column, stats.Select(s => (long)s.Min).ToArray());
                }
                else foreach (string column in new[] { Buffs, Buffs + "2" })
                {
                    long[] values = [.. RowOf(made, "Flasks").Ints(column).Select(n => (long)n)];
                    for (int i = 0; i < Math.Min(values.Length, buff.Stats.Length); i++) if (now[i] != effects[i]) values[i] = now[i].Min;
                    if (values.Length > 0) Set("Flasks", flask, column, values);
                }
            }
        }
        Field("implicits", v => ReadImplicits(made, v, Set, warnings, errors));
        if (errors.Count > before) return null;
        var result = new ForgedRows(made.Key, cells);
        result.Warnings.AddRange(warnings);
        return result;

        void Together(string table, string one, string other, Func<long, long, bool> fine, string why)
        {
            if (!made.Rows.TryGetValue(table, out int at) || !cells.TryGetValue((table, at), out var changed)) return;
            long Now(string column) => changed.TryGetValue(column, out var value) ? (long)value : ClientTables.Table(table)[at].Int(column);
            if (!fine(Now(one), Now(other))) errors.Add(new(why, line));
        }
    }

    /// <summary>5, [5, 10] or "(5-10)".</summary>
    static (decimal Min, decimal Max) Two(TomlValue value, NumberField field)
    {
        decimal[] numbers = value.Value switch
        {
            long or double => [Number(value)],
            List<TomlValue> { Count: 2 } two => [.. two.Select(Number)],
            string words when Range.Match(words.Trim()) is { Success: true } m => [Steps.Parse(m.Groups[1].Value), Steps.Parse(m.Groups[2].Value)],
            _ => throw Wrong(),
        };
        if (numbers.Length > 1 && field.MaxColumn is null) throw new ForgeError($"{field.Name} is one number: it doesn't roll", value.Line);
        return (numbers.Min(), numbers.Max());

        decimal Number(TomlValue n) => n.Value switch { long whole => whole, double real when Math.Abs(real) < 1e9 => (decimal)real, _ => throw Wrong() };
        ForgeError Wrong() => new($"{field.Name} is a number" + (field.MaxColumn is null ? "" : ", or the lowest and the highest: [5, 10]"), value.Line);
    }

    void ReadImplicits(Base made, TomlValue value, Action<string, int, string, object> set, List<string> warnings, List<ForgeError> errors)
    {
        var wanted = Uniques.WantedList(value, "implicits");
        int[] stock = _table[made.Row].Ints(Implicits);
        var own = stock.Select(_modifiers.At).OfType<Modifiers.Entry>().ToList();
        int domain = _table[made.Row].Int("ModDomain");
        var chosen = new int?[wanted.Count];
        // As the game has them first, so an edited line can't take another line's modifier; then those with other numbers.
        for (int pass = 0; pass < 3; pass++)
            for (int i = 0; i < wanted.Count; i++)
            {
                if (chosen[i] is not null) continue;
                var want = wanted[i];
                try
                {
                    if (want.Hidden || want.Fractured) throw new ForgeError("an implicit of a base item has only mod and id", want.Line);
                    if (want.Id is { } id)
                    {
                        var named = _modifiers.Find(id) ?? throw new ForgeError($"there is no modifier \"{id}\"", want.Line);
                        if (named.IsMap) throw new ForgeError($"{named.Id} is a map's modifier", want.Line);
                        chosen[i] = Take(named, want);
                        continue;
                    }
                    var line = ModText.Read(want.Words!);
                    if (pass < 2)
                    {
                        if (own.FirstOrDefault(o => !chosen.Contains(o.Row) && (pass == 0 ? ModText.Same(Words(o), line)
                            : _modifiers.TextOf(o).Fit(_modifiers.StatsOf(o.Row), want.Words!) is not null)) is { } mine) chosen[i] = Take(mine, want);
                        continue;
                    }
                    chosen[i] = Existing(domain, line)?.Row ?? New(want);
                }
                catch (ForgeError e) { errors.Add(e); chosen[i] = -1; }
            }
        if (chosen.GroupBy(c => c).Any(g => g.Key >= 0 && g.Count() > 1)) { errors.Add(new("the same implicit is in this list twice", value.Line)); return; }
        if (chosen.Contains(-1)) return;
        long[] now = [.. chosen.Select(c => (long)c!.Value)];
        if (!now.SequenceEqual(stock.Select(s => (long)s))) set(Items, made.Row, Implicits, now);

        ModText.Line Words(Modifiers.Entry entry) => _modifiers.TextOf(entry).Worded(_modifiers.StatsOf(entry.Row));

        // A modifier with other numbers is that modifier changed, so for everything that has it.
        int Take(Modifiers.Entry entry, Uniques.Wanted want)
        {
            var ranges = _modifiers.StatsOf(entry.Row);
            if (want.Words is null || ModText.Same(Words(entry), ModText.Read(want.Words))) return entry.Row;
            var fitted = _modifiers.TextOf(entry).Fit(ranges, want.Words) ?? throw new ForgeError($"{entry.Id} can't read \"{Uniques.OneLine(want.Words)}\": leave its id out to give the base an effect of its own, or change it with [modifiers.{entry.Id}]", want.Line);
            foreach (var (column, number) in Modifiers.RangeCells(ClientTables.Table(DatTable.Mods.Name)[entry.Row], ranges, fitted)) set(DatTable.Mods.Name, entry.Row, column, number);
            var others = _modifiers.On(entry.Id).Where(o => o != made.Name).ToList();
            if (others.Count > 0) warnings.Add($"{made.Key}: its implicit {entry.Id} is changed for {string.Join(", ", others.Take(5))}{(others.Count > 5 ? $" and {others.Count - 5} more" : "")} too");
            return entry.Row;
        }

        Modifiers.Entry? Existing(int of, ModText.Line line)
        {
            _implicitsByWords ??= _modifiers.Items.Where(e => e.Generation == 3).GroupBy(e => (e.Domain, Words(e).Key)).ToDictionary(g => g.Key,
                g => g.OrderByDescending(e => _having.ContainsKey(e.Row)).ThenBy(e => e.Row).ToList());
            return _implicitsByWords.GetValueOrDefault((of, line.Key))?.FirstOrDefault(e => ModText.Same(Words(e), line));
        }

        // An effect the game has no implicit for gets a row of this base's own.
        int New(Uniques.Wanted want)
        {
            var tags = new HashSet<string>(made.Tags.Split(", "), StringComparer.Ordinal);
            var effects = new Effects(_slots, [], Effects.Usual(domain, [tags]), made.Rows.ContainsKey("WeaponTypes") || made.Rows.ContainsKey("ArmourTypes"), made.Key, warnings);
            var stats = _text.Compose(want.Words!, null, effects.Pick, out string? unread)
                ?? throw new ForgeError(Modifiers.Unread(_text, unread ?? Uniques.OneLine(want.Words!)), want.Line);
            return _slots.RowOf(_slots.Take($"bases.{made.Key}", stats, domain, null, replaces: false, beyond: false, want.Line));
        }
    }
}
