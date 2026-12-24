using System.Text;
using GameServer.Core;

namespace ItemForge;

/// <summary>The words for each kind of modifier: the client has files of its own for what maps and a few other things show.</summary>
public sealed class ModTexts(ModText items, Func<string, string?> read)
{
    static readonly Dictionary<int, string> Files = new()
    {
        [5] = "map_stat_descriptions", [11] = "atlas_stat_descriptions", [14] = "map_stat_descriptions", [16] = "map_stat_descriptions",
        [17] = "map_stat_descriptions", [18] = "map_stat_descriptions", [19] = "map_stat_descriptions", [20] = "map_stat_descriptions",
        [22] = "map_stat_descriptions", [25] = "map_stat_descriptions", [31] = "map_stat_descriptions", [33] = "map_stat_descriptions",
        [36] = "map_stat_descriptions", [37] = "map_stat_descriptions", [39] = "map_stat_descriptions", [40] = "map_stat_descriptions",
        [7] = "sanctum_relic_stat_descriptions", [12] = "leaguestone_stat_descriptions", [23] = "heist_equipment_stat_descriptions",
        [27] = "expedition_relic_stat_descriptions", [29] = "primordial_altar_stat_descriptions", [30] = "sentinel_stat_descriptions",
        [34] = "tincture_stat_descriptions", [38] = "graft_stat_descriptions",
    };

    public static readonly string[] TextFiles = [.. Files.Values.Distinct()];

    readonly Dictionary<string, ModText> _texts = new(StringComparer.Ordinal);

    /// <summary>The words of a modifier domain; the items' own while the client half hasn't kept the file yet.</summary>
    public ModText Of(int domain)
    {
        if (!Files.TryGetValue(domain, out string? file)) return items;
        if (_texts.TryGetValue(file, out var text)) return text;
        bool there = true;
        string? Read(string name) => read(name) is { } words ? words : (there = false, "").Item2;
        text = ModText.OfClient(file, Read, ClientTables.Table("stat_descriptions").SelectMany(r => (r.Text("block") ?? "").Split('\n')), alsoGame: true);
        return _texts[file] = there ? text : items;
    }

    /// <summary>Where to look for a line that the words of a kind don't have: what maps say, then what items do. None for what items say.</summary>
    public IEnumerable<ModText> Besides(ModText words)
    {
        if (words == items) yield break;
        foreach (var other in new[] { Of(5), items, Of(11) }.Distinct())
            if (other != words) yield return other;
    }
}

/// <summary>
/// Writes the modifiers of items and of maps as TOML and turns edited TOML back into rows of the game's Mods table: what a
/// modifier rolls between, the item level it needs and how often each kind of item gets it.
/// </summary>
public sealed class Modifiers
{
    public const string ForItems = "modifiers", ForMaps = "map_modifiers";
    const int MostStats = 8, MostWeight = 1_000_000, MostPercent = 1000;
    static readonly string Table = DatTable.Mods.Name;

    public static readonly string[] Fields = ["name", "level", "max_level", "effects", "stats", "weights", "generation_weights"];

    /// <summary>The domains of what characters wear, use or socket, with what they are.</summary>
    static readonly Dictionary<int, string> ItemDomains = new()
    {
        [1] = "item", [2] = "flask", [7] = "sanctum_relic", [9] = "crafted", [10] = "jewel", [13] = "abyss_jewel", [16] = "delve", [21] = "cluster_jewel",
        [23] = "heist_gear", [24] = "heist_trinket", [26] = "veiled", [28] = "unveiled", [30] = "sentinel", [32] = "sanctum_item", [34] = "tincture",
        [35] = "charm", [38] = "graft", [41] = "mercenary", [42] = "special",
    };

    static readonly Dictionary<int, string> MapDomains = new()
    {
        [5] = "map", [11] = "atlas", [12] = "leaguestone", [14] = "fragment", [17] = "delve_map", [18] = "synthesis_map", [19] = "synthesised_map",
        [20] = "synthesis_node", [22] = "heist_contract", [25] = "watchstone", [27] = "expedition_logbook", [31] = "memory",
        [33] = "crucible_map", [36] = "necropolis", [37] = "map_relic", [39] = "deepwater_chart", [40] = "deepwater_border",
    };

    /// <summary>A modifier of the game's table.</summary>
    public sealed record Entry(string Id, int Row, int Domain, int Generation, string Name)
    {
        public bool IsMap => MapDomains.ContainsKey(Domain);
    }

    readonly ClientTable _table = ClientTables.Table(Table);
    readonly Dictionary<string, Entry> _items = new(StringComparer.OrdinalIgnoreCase), _maps = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _others = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<int, Entry> _byRow = [];
    readonly string[] _statIds, _tags;
    readonly Dictionary<string, int> _tagRows = new(StringComparer.OrdinalIgnoreCase);
    readonly ModTexts _texts;
    readonly ILookup<string, string> _on;
    readonly HashSet<string> _onBases;
    readonly Slots _slots;

    public static bool IsItemDomain(int domain) => ItemDomains.ContainsKey(domain);

    /// <summary>The modifiers of items.</summary>
    public IEnumerable<Entry> Items => _items.Values;

    public int Count => _items.Count;
    public int MapCount => _maps.Count;

    /// <param name="on">What has each modifier without having rolled it: uniques.</param>
    /// <param name="onBases">What has it as its implicit: base items.</param>
    public Modifiers(ModTexts texts, Slots slots, IEnumerable<(string Mod, string On)> on, IEnumerable<(string Mod, string On)> onBases)
    {
        (_texts, _slots) = (texts, slots);
        var implicits = onBases.ToList();
        _onBases = implicits.Select(i => i.Mod).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _on = on.Concat(implicits).Distinct().ToLookup(o => o.Mod, o => o.On, StringComparer.OrdinalIgnoreCase);
        _statIds = [.. ClientTables.Table("Stats").Select(r => r.Text("Id") ?? "")];
        _tags = [.. ClientTables.Table("Tags").Select(r => r.Text("Id") ?? "")];
        for (int i = 0; i < _tags.Length; i++) _tagRows.TryAdd(_tags[i], i);
        foreach (var row in _table)
        {
            string id = row.Text("Id") ?? "";
            int domain = row.Int("Domain");
            // Those of the battle royale never roll, and Item Forge's own are not the game's.
            if (id.Length == 0 || Slots.IsSlot(id) || id.Contains("Royale", StringComparison.Ordinal)) continue;
            var entry = new Entry(id, row.Index, domain, row.Int("GenerationType"), row.Text("Name") ?? "");
            if (ItemDomains.ContainsKey(domain)) _items.TryAdd(id, entry);
            else if (MapDomains.ContainsKey(domain)) _maps.TryAdd(id, entry);
            else { _others.TryAdd(id, domain == 3 ? "a monster's modifier" : domain == 4 ? "a chest's modifier" : domain == 29 ? "an altar's modifier, which the server reads by itself" : "a modifier the game doesn't use on items"); continue; }
            _byRow[row.Index] = entry;
        }
    }

    public Entry? At(int row) => _byRow.GetValueOrDefault(row);

    public Entry? Find(string id) => _items.GetValueOrDefault(id) ?? _maps.GetValueOrDefault(id);

    /// <summary>The uniques and base items that have the modifier.</summary>
    public IReadOnlyList<string> On(string id) => [.. _on[id]];

    /// <summary>A modifier's stats with what each rolls between, in the row's order.</summary>
    public List<StatRange> StatsOf(int row)
    {
        var stats = new List<StatRange>();
        for (int i = 1; i <= MostStats && _table[row].IntOrNull($"StatsKey{i}") is { } key; i++)
        {
            int a = _table[row].Int($"Stat{i}Min"), b = _table[row].Int($"Stat{i}Max");
            stats.Add(new(key >= 0 && key < _statIds.Length ? _statIds[key] : $"#{key}", Math.Min(a, b), Math.Max(a, b)));
        }
        return stats;
    }

    public ModText TextOf(Entry entry) => _texts.Of(entry.Domain);

    /// <summary>Where to look for a line that the words for this one don't have.</summary>
    public IEnumerable<ModText> Besides(Entry entry) => _texts.Besides(TextOf(entry));

    // ---- Writing ----

    /// <summary>The reference files: name and text.</summary>
    public Dictionary<string, string> Write(bool maps)
    {
        string kind = maps ? ForMaps : ForItems;
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in (maps ? _maps : _items).Values.GroupBy(FileOf))
        {
            var text = new StringBuilder("# Written by Item Forge: changes here are lost. To change a modifier, copy its [header] and the lines to change\n"
                + "# into a .toml file in the edits folder. Lines left out stay as the game has them. A number in brackets, (10-20), is\n"
                + "# what it rolls between. weights: the first tag an item has decides how often it gets the modifier, 0 is never.\n"
                + (maps ? "# What a league adds to an area by itself (Delirium, Ritual, Expedition, Heist wings, strongboxes...) can keep the game's\n# numbers and weights, also where the game then shows yours.\n" : ""));
            foreach (var entry in group.OrderBy(e => e.Row)) text.Append('\n').Append(Write(entry, kind));
            files[group.Key + ".toml"] = text.ToString();
        }
        return files;
    }

    string FileOf(Entry entry)
    {
        string of = entry.IsMap ? MapDomains[entry.Domain] : ItemDomains[entry.Domain];
        string what = entry.Generation switch
        {
            1 => "prefixes", 2 => "suffixes", 5 => "corrupted", 10 => "enchantments", 19 or 21 or 22 => "enchantments_other", 24 or 25 => "scourge",
            28 => "searing_exarch", 29 => "eater_of_worlds", 31 or 32 => "crucible",
            _ when entry.Id.StartsWith("Synthesis", StringComparison.Ordinal) => "synthesis",
            _ when entry.Id.StartsWith("Mutated", StringComparison.Ordinal) || entry.Id.StartsWith("Divergent", StringComparison.Ordinal) => "foulborn",
            _ when _onBases.Contains(entry.Id) => "implicits",
            _ when _on.Contains(entry.Id) => "uniques",
            _ => "other",
        };
        return $"{of}_{what}";
    }

    static string Key(string id) => id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ? id : TomlReader.Quote(id);

    public string Write(Entry entry, string kind)
    {
        var row = _table[entry.Row];
        var text = new StringBuilder($"[{kind}.{Key(entry.Id)}]\n");
        var on = On(entry.Id);
        if (on.Count > 0) text.Append($"# On {string.Join(", ", on.Take(6))}{(on.Count > 6 ? $" and {on.Count - 6} more" : "")}.\n");
        if (entry.Name.Length > 0) text.Append($"name = {TomlReader.Quote(entry.Name)}\n");
        if (row.Int("Level") > 1 || entry.Generation is 1 or 2) text.Append($"level = {row.Int("Level")}\n");
        if (row.IntOrNull("MaxLevel") is > 0 and not 100 and var most) text.Append($"max_level = {most}\n");
        text.Append(WriteStats(StatsOf(entry.Row), TextOf(entry)));
        Weights("weights", "SpawnWeight");
        Weights("generation_weights", "GenerationWeight");
        return text.ToString();

        void Weights(string name, string column)
        {
            var list = WeightsOf(row, column);
            if (list.Count > 0) text.Append($"{name} = {{ {string.Join(", ", list.Select(w => $"{Key(w.Tag)} = {w.Weight}"))} }}\n");
        }
    }

    /// <summary>effects with the lines the stats show, and stats with those no line shows.</summary>
    public static string WriteStats(IReadOnlyList<StatRange> stats, ModText words)
    {
        var lines = words.Word(stats);
        var rest = stats.Where(s => s is not (_, 0, 0) && !words.Says(stats, s.Stat)).DistinctBy(s => s.Stat).ToList();
        string text = lines.Count == 0 ? rest.Count > 0 || stats.Count == 0 ? "" : "effects = []\n"
            : lines.Count == 1 ? $"effects = [{TomlReader.Quote(lines[0])}]\n" : $"effects = [\n{string.Concat(lines.Select(l => $"\t{TomlReader.Quote(l)},\n"))}]\n";
        // One twice can't be named: it is only shown.
        string mark = stats.DistinctBy(s => s.Stat).Count() < stats.Count ? "# " : "";
        return text + (rest.Count == 0 ? "" : $"{mark}stats = {{ {string.Join(", ", rest.Select(s => $"{TomlReader.Quote(s.Stat)} = {(s.Min == s.Max ? s.Min : $"[{s.Min}, {s.Max}]")}"))} }}\n");
    }

    List<(string Tag, int Weight)> WeightsOf(ClientRow row, string column) =>
        [.. row.Ints(column + "_TagsKeys").Zip(row.Ints(column + "_Values"), (tag, weight) => (tag >= 0 && tag < _tags.Length ? _tags[tag] : $"#{tag}", weight))];

    // ---- Reading ----

    public ForgedRows? Read(string kind, string key, TomlTable fields, int line, List<ForgeError> errors)
    {
        bool maps = kind == ForMaps;
        if (!(maps ? _maps : _items).TryGetValue(key, out var entry))
        {
            errors.Add(new(Missing(key, maps), line));
            return null;
        }
        int before = errors.Count;
        var row = _table[entry.Row];
        var cells = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (name, value) in fields.Items)
            if (!Fields.Contains(name, StringComparer.OrdinalIgnoreCase))
                errors.Add(new($"\"{name}\" is not something a modifier has{Uniques.Near(name, Fields)}", value.Line));
        void Field(string name, Action<TomlValue> read)
        {
            if (!fields.Items.TryGetValue(name, out var value)) return;
            try { read(value); } catch (ForgeError e) { errors.Add(e); }
        }

        Field("name", v =>
        {
            if (v.Value is not string name || name.Contains('\n')) throw new ForgeError("name is a text on one line", v.Line);
            if (name != entry.Name) cells["Name"] = name;
        });
        Field("level", v =>
        {
            // Some of the game's own, which never drop, are far above any item.
            if (v.Value is long same && same == row.Int("Level")) return;
            cells["Level"] = (long)Uniques.Whole(v, "level", 0, 100);
        });
        Field("max_level", v => { if (Uniques.Whole(v, "max_level", 1, 1_000_000) is var most && most != (row.IntOrNull("MaxLevel") is > 0 and var m ? m : 100)) cells["MaxLevel"] = (long)most; });
        var stock = StatsOf(entry.Row);
        var warnings = new List<string>();
        // The words for what it can be on: its tags that let it roll there.
        var kinds = WeightsOf(row, "SpawnWeight").Where(w => w.Weight > 0).Select(w => (IReadOnlySet<string>)new HashSet<string>(StringComparer.Ordinal) { w.Tag, "default" }).ToList();
        var now = ReadStats(stock, TextOf(entry), rolls: true, Field, errors, new(_slots, stock.Select(s => s.Stat), Effects.Usual(entry.Domain, kinds),
            stock.Any(s => _slots.IsLocal(s.Stat)), entry.Id, warnings), besides: () => Besides(entry));
        Weights("weights", "SpawnWeight");
        Weights("generation_weights", "GenerationWeight");
        if (errors.Count > before) return null;
        bool other = !SameStats(stock, now);
        if (!other) foreach (var (name, value) in RangeCells(row, stock, now)) cells[name] = value;
        else try { _slots.Take($"{kind}.{entry.Id}", now, entry.Domain, entry.Id, replaces: true, Beyond(entry, stock, now), line); }
        catch (ForgeError e) { errors.Add(e); return null; }
        var result = new ForgedRows(entry.Id, cells.Count == 0 ? [] : new() { [(Table, entry.Row)] = cells }) { Replaced = other ? entry.Row : null };
        result.Warnings.AddRange(warnings);
        return result;

        void Weights(string name, string column) => Field(name, v =>
        {
            if (v.Value is not TomlTable table) throw new ForgeError($"{name} is written {{ body_armour = 1000, default = 0 }}", v.Line);
            var list = WeightsOf(row, column);
            var added = new List<(string, int)>();
            foreach (var (tag, value) in table.Items)
            {
                if (!_tagRows.TryGetValue(tag, out int at)) throw new ForgeError($"there is no tag \"{tag}\"{Uniques.Near(tag, _tagRows.Keys)}", value.Line);
                int weight = Uniques.Whole(value, tag, 0, column == "SpawnWeight" ? MostWeight : MostPercent), known = list.FindIndex(w => w.Tag == _tags[at]);
                if (known >= 0) list[known] = (_tags[at], weight);
                // The first tag an item has decides: "default", which every item has, comes last and a new one before what was there.
                else if (_tags[at] == "default") list.Add((_tags[at], weight));
                else added.Add((_tags[at], weight));
            }
            list.InsertRange(0, added);
            if (list.SequenceEqual(WeightsOf(row, column))) return;
            if (added.Count > 0 || list.Count > row.Ints(column + "_Values").Length) cells[column + "_TagsKeys"] = list.Select(w => (long)_tagRows[w.Tag]).ToArray();
            cells[column + "_Values"] = list.Select(w => (long)w.Weight).ToArray();
        });
    }

    public static bool SameStats(IReadOnlyList<StatRange> a, IReadOnlyList<StatRange> b) => a.Select(s => s.Stat).SequenceEqual(b.Select(s => s.Stat), StringComparer.Ordinal);

    /// <summary>Whether what a modifier does besides its stats still belongs to it: while something it says is left.</summary>
    bool Beyond(Entry entry, List<StatRange> stock, List<StatRange> now)
    {
        var says = stock.Where(s => TextOf(entry).Says(stock, s.Stat)).Select(s => s.Stat).ToList();
        return says.Count == 0 || now.Any(s => s is not { Min: 0, Max: 0 } && says.Contains(s.Stat));
    }

    string Missing(string key, bool maps)
    {
        if ((maps ? _items : _maps).ContainsKey(key)) return $"{key} is {(maps ? "an item's" : "a map's")} modifier: write [{(maps ? ForItems : ForMaps)}.{key}]";
        if (_others.TryGetValue(key, out string? what)) return $"{key} is {what}, which can't be changed here";
        var all = maps ? _maps : _items;
        // The name an item shows is that of a tier; the same one can be on several.
        var named = all.Values.Where(e => e.Name.Equals(key, StringComparison.OrdinalIgnoreCase)).Select(e => e.Id).ToList();
        if (named.Count > 0) return $"modifiers go by the game's id: \"{key}\" is the name of {string.Join(", ", named.Take(8))}{(named.Count > 8 ? $" and {named.Count - 8} more" : "")}";
        return $"there is no modifier \"{key}\": they go by the game's id, as in ../reference/{(maps ? ForMaps : ForItems)}{Uniques.Near(key, all.Keys)}";
    }

    /// <summary>The columns that differ. Where Ruthless has numbers of its own, a changed one counts there too.</summary>
    public static Dictionary<string, object> RangeCells(ClientRow row, IReadOnlyList<StatRange> stock, IReadOnlyList<StatRange> now)
    {
        var cells = new Dictionary<string, object>(StringComparer.Ordinal);
        for (int i = 0; i < stock.Count; i++)
        {
            if (stock[i] == now[i]) continue;
            foreach (string of in row.BoolOrNull("HasHardmodeStatValues") == true ? new[] { "", "Hardmode" } : [""])
                (cells[$"Stat{i + 1}Min{of}"], cells[$"Stat{i + 1}Max{of}"]) = ((long)now[i].Min, (long)now[i].Max);
        }
        return cells;
    }

    /// <summary>What effects and stats make of a modifier's stats; the stock ones where they say nothing. The same stats in the same
    /// order come back while only numbers differ. Else what the lines say comes first, then what no line of the game's said.</summary>
    /// <param name="rolls">Whether a number can be a range.</param>
    /// <param name="most">How many stats it can have.</param>
    /// <param name="besides">Where to look for a line these words don't have.</param>
    public static List<StatRange> ReadStats(List<StatRange> stock, ModText words, bool rolls, Action<string, Action<TomlValue>> field, List<ForgeError> errors, Effects effects,
        int most = Slots.Most, Func<IEnumerable<ModText>>? besides = null)
    {
        var now = stock.ToList();
        bool twice = stock.Select(s => s.Stat).Distinct(StringComparer.Ordinal).Count() < stock.Count;
        field("effects", v =>
        {
            if (v.Value is not List<TomlValue> list) throw new ForgeError("effects needs a list: [ \"...\", \"...\" ]", v.Line);
            var lines = list.Select(l => l.Value is string s && s.Trim().Length > 0 ? s.Trim() : throw new ForgeError("each of the effects is a text in quotes", l.Line)).ToList();
            var line = ModText.Read(string.Join(' ', lines));
            if (ModText.Same(words.Worded(stock), line)) return;
            if (!rolls && line.Numbers.Any(n => n.Min != n.Max)) throw new ForgeError("these can't roll: each needs one number, not a range", v.Line);
            string all = string.Join('\n', lines);
            if (!twice && (words.Fit(stock, all, drop: true) ?? words.Fit(stock, string.Join('\n', InOrder(words.Word(stock), lines)), drop: true)) is { } same)
            {
                now = same;
                return;
            }
            var said = words.Compose(all, stat => stock.FirstOrDefault(s => s.Stat == stat) is { Stat: not null } s ? s : null, effects.Pick, out string? unread, besides,
                line => effects.Warnings.Add($"{effects.Of}: the game has \"{line}\" only for other things than this, so it may work without being shown"))
                ?? throw new ForgeError(unread is null ? $"no modifier can read \"{string.Join(" / ", lines)}\": the game shows some of these lines only together" : Unread(words, unread), v.Line);
            var rest = stock.Where(s => s is not { Min: 0, Max: 0 } && said.All(n => n.Stat != s.Stat) && !words.Says(stock, s.Stat)).DistinctBy(s => s.Stat).ToList();
            if (rest.Count > 0) effects.Warnings.Add($"{effects.Of} keeps what no line of it says: {string.Join(", ", rest.Select(s => s.Stat))}. stats = {{ {TomlReader.Quote(rest[0].Stat)} = 0 }} takes it away");
            now = [.. said, .. rest];
        });
        field("stats", v =>
        {
            if (v.Value is not TomlTable table) throw new ForgeError("stats is written { name_of_the_stat = 5 }" + (rolls ? " or { name_of_the_stat = [5, 10] }" : ""), v.Line);
            foreach (var (stat, value) in table.Items)
                try
                {
                    int at = now.FindIndex(s => s.Stat.Equals(stat, StringComparison.OrdinalIgnoreCase));
                    if (at < 0 && !effects.Slots.StatRows.ContainsKey(stat)) throw new ForgeError($"there is no stat \"{stat}\"{Uniques.Near(stat, effects.Slots.StatRows.Keys)}", value.Line);
                    int[] range = value.Value switch
                    {
                        List<TomlValue> { Count: 2 } two when rolls => [.. two.Select(n => Uniques.Whole(n, stat, -1_000_000_000, 1_000_000_000))],
                        List<TomlValue> => throw new ForgeError(rolls ? $"{stat} needs the lowest and the highest number: [5, 10]" : $"{stat} needs one number: this can't roll", value.Line),
                        _ => [.. Enumerable.Repeat(Uniques.Whole(value, stat, -1_000_000_000, 1_000_000_000), 2)],
                    };
                    if (at >= 0)
                    {
                        now[at] = new(now[at].Stat, range.Min(), range.Max());
                        // One the game has twice is there once then.
                        for (int i = now.Count - 1; i > at; i--) if (now[i].Stat == now[at].Stat) now.RemoveAt(i);
                    }
                    else if (range is not [0, 0]) now.Add(new(effects.Slots.StatRows.Keys.First(s => s.Equals(stat, StringComparison.OrdinalIgnoreCase)), range.Min(), range.Max()));
                }
                catch (ForgeError e) { errors.Add(e); }
            if (!SameStats(stock, now) && now.Count(s => s is not { Min: 0, Max: 0 }) is var count && count > most) errors.Add(new($"these are {count} stats, and it can have {most}", v.Line));
        });
        return now;
    }

    /// <summary>The written lines in the order the game has them, by their words; one worded otherwise takes a place left over.</summary>
    static IEnumerable<string> InOrder(List<string> stock, List<string> lines)
    {
        var left = lines.SelectMany(l => l.Split('\n')).ToList();
        var places = stock.Select(s =>
        {
            int at = left.FindIndex(l => ModText.Read(l).Key == ModText.Read(s).Key);
            if (at < 0) return null;
            string found = left[at];
            left.RemoveAt(at);
            return found;
        }).ToList();
        foreach (string? place in places)
            if (place is not null) yield return place;
            else if (left.Count > 0) { yield return left[0]; left.RemoveAt(0); }
        foreach (string rest in left) yield return rest;
    }

    public static string Unread(ModText words, string line) => words.Knows(line)
        ? $"\"{line}\" has a number the game can't show, or says what another line here says"
        : $"no effect in the game reads \"{line}\"" + (words.NearLine(line) is { } near ? $" (did you mean \"{near}\"?)" : "");
}
