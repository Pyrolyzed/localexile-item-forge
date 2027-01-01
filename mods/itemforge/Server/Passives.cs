using System.Text;
using GameServer.Core;

namespace ItemForge;

/// <summary>
/// Writes the passives of the skill tree, the ascendancies, cluster jewels and the Atlas tree as TOML and turns edited
/// TOML back into rows of the game's PassiveSkills table, which holds them all.
/// </summary>
public sealed class Passives
{
    /// <summary>The most stats a passive can have: the table has a value for so many.</summary>
    const int MostStats = 5;

    public static readonly string[] Fields = ["name", "effects", "stats", "points", "flavor_text", "icon", "ruthless"];
    static readonly string[] RuthlessFields = ["name", "effects", "stats", "points"];

    /// <summary>The client's description files that passives use.</summary>
    public static readonly string[] TextFiles = ["passive_skill_stat_descriptions", "atlas_stat_descriptions", "map_stat_descriptions"];

    /// <summary>The columns of what a passive does, in the game and in Ruthless, where some differ.</summary>
    sealed record Side(string Name, string Stats, string Suffix, string Points)
    {
        public static readonly Side Game = new("Name", "Stats", "", "SkillPointsGranted"),
            Ruthless = new("NameHardmode", "StatsHardmode", "Hardmode", "SkillPointsGrantedHardmode");
        public string Value(int stat) => $"Stat{stat + 1}Value{Suffix}";
    }

    sealed record Passive(string Key, string Id, int Row, string File, string About, bool Atlas);

    readonly ClientTable _table = ClientTables.Table(DatTable.Passives.Name);
    readonly Dictionary<string, Passive> _passives = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Passive> _byId = new(StringComparer.OrdinalIgnoreCase);
    readonly ILookup<string, Passive> _byName;
    /// <summary>What can't be changed, and why, by its id.</summary>
    readonly Dictionary<string, string> _fixed = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _icons;
    readonly string[] _statIds;
    readonly Dictionary<string, int> _statRows = new(StringComparer.Ordinal);
    readonly Func<string, string?> _read;
    readonly Dictionary<string, ModText> _texts = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Keys => _passives.Keys;

    /// <param name="read">A client description file's text by its name, or null when it isn't there.</param>
    public Passives(Func<string, string?> read)
    {
        _read = read;
        _statIds = [.. ClientTables.Table("Stats").Select(r => r.Text("Id") ?? "")];
        for (int i = 0; i < _statIds.Length; i++) _statRows.TryAdd(_statIds[i], i);
        _icons = [.. _table.Select(r => r.Text("Icon_DDSFile") ?? "").Where(i => i.Length > 0)];
        var classes = ClientTables.Table("Ascendancy");
        var bloodlines = ClientTables.Table("Descendancy");
        var onTree = ClientTables.TableOrEmpty("passive_graph_group_nodes").Select(r => r.Int("id")).ToHashSet();
        var effects = ClientTables.Table("GrantedEffects");
        var levels = ClientTables.Table("GrantedEffectsPerLevel");
        var skills = ClientTables.Table("ActiveSkills");

        // Keystones and notables go by their name when no other has it, the many small ones by the game's id.
        bool Shown(ClientRow r) => onTree.Contains(r.Int("PassiveSkillGraphId")) || r.Bool("IsExpansion") || r.Bool("IsAnointmentOnly");
        var ids = _table.Select(r => r.Text("Id") ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var named = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var same in _table.Where(r => (r.Bool("IsKeystone") || r.Bool("IsNotable")) && Why(r) is null).GroupBy(r => Uniques.Snake(r.Text("Name")!)))
        {
            // An old one off the tree or a Phrecia one doesn't keep the one on the tree from the name.
            var shown = same.Where(Shown).ToList();
            var usual = shown.Where(r => !Phrecia(r)).ToList();
            if ((usual.Count > 0 ? usual : shown.Count > 0 ? shown : [.. same]) is [var one] && same.Key.Length > 0 && !ids.Contains(same.Key)) named[same.Key] = one.Index;
        }
        foreach (var row in _table)
        {
            string id = row.Text("Id") ?? "", name = row.Text("Name") ?? "";
            if (Why(row) is { } why) { _fixed[id] = why; continue; }
            bool atlas = row.Int("SkillType") == 1, keystone = row.Bool("IsKeystone"), notable = row.Bool("IsNotable"), tree = Shown(row);
            string kind = keystone ? "Keystone" : notable ? "Notable" : "Small passive", place, file;
            if (atlas)
            {
                place = "on the Atlas tree";
                file = keystone ? "atlas_keystones" : notable ? "atlas_notables" : "atlas_small";
            }
            else if (row.IntOrNull("AscendancyKey") is { } ascendancy)
            {
                string of = classes[ascendancy].Text("Name") is { Length: > 0 } n ? n : classes[ascendancy].Text("Id") ?? "";
                place = $"of the {of}";
                file = "ascendancy_" + Uniques.Snake(of);
                if (Phrecia(row))
                {
                    string league = classes[ascendancy].Text("LeagueName") is { Length: > 0 } l ? l : of;
                    place = $"of the {league}, the {of}'s place in Legacy of Phrecia";
                    file = "phrecia_" + Uniques.Snake(league);
                }
            }
            else if (row.IntOrNull("DescendancyKey") is > 0 and var bloodline)
            {
                place = $"of the {bloodlines[bloodline].Text("Name")}";
                file = "bloodlines";
            }
            else if (row.Bool("IsExpansion"))
            {
                place = "on cluster jewels";
                file = keystone || notable ? "cluster_notables" : "cluster_small";
            }
            else
            {
                place = "on the skill tree";
                file = keystone ? "keystones" : notable ? "notables" : "small";
                if (row.Bool("IsAnointmentOnly")) place = "only from anointing";
            }
            if (!tree)
            {
                place += ", but not on the one the game has now: an item may still grant it";
                if (row.IsNull("AscendancyKey")) file = "not_on_the_tree";
            }
            string key = named.GetValueOrDefault(Uniques.Snake(name), -1) == row.Index ? Uniques.Snake(name) : id;
            var about = new StringBuilder($"# {kind} {place}." + (key != id ? $" The game's id: {id}" : "") + "\n");
            if (row.IntOrNull("GrantedEffectsPerLevel") is { } level && effects[levels[level].Int("GrantedEffect")] is var effect)
                about.Append($"# It grants the skill {(effect.IntOrNull("ActiveSkill") is { } s ? skills[s].Text("DisplayedName") : effect.Text("Id"))}, whatever its effects say.\n");
            if (row.Ints("PassiveSkillBuffs").Length > 0) about.Append("# It gives a buff of its own, which keeps the game's numbers.\n");
            _passives[key] = _byId[id] = new(key, id, row.Index, file, about.ToString(), atlas);
        }
        _byName = _byId.Values.Where(p => _table[p.Row].Text("Name") is { Length: > 0 }).ToLookup(p => Uniques.Snake(_table[p.Row].Text("Name")!), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A passive of the ascendancies the Legacy of Phrecia event had, which share the usual ones' class.</summary>
    static bool Phrecia(ClientRow row) => (row.Text("Id") ?? "").StartsWith("AscendancyCustom", StringComparison.Ordinal);

    /// <summary>Why a row is none of the passives that can be changed, or null.</summary>
    static string? Why(ClientRow row)
    {
        string name = row.Text("Name") ?? "";
        return !row.IsNull("MasteryGroup") ? "is a mastery: change what its choices do with [masteries.<id>], as ../reference/masteries has them"
            : !row.IsNull("BrequelSubTree") ? "is on the Genesis Tree, which can't be changed yet"
            : row.Bool("IsJewelSocket") ? "is a jewel socket"
            : row.Bool("IsProxyPassive") || row.Bool("IsJustIcon") ? "is only a picture on the tree"
            : row.Ints("Characters").Length > 0 || row.Bool("IsAscendancyStartingNode") || row.Text("Id") == "atlas_start_node" ? "is where a tree starts"
            : name.Length == 0 || name.StartsWith('[') || (row.Text("Id") ?? "").StartsWith("royale", StringComparison.OrdinalIgnoreCase) ? "is not in use in the game"
            : null;
    }

    ModText Wording(Passive passive)
    {
        string file = TextFiles[passive.Atlas ? 1 : 0];
        if (!_texts.TryGetValue(file, out var text))
            _texts[file] = text = ModText.OfClient(file, _read, ClientTables.Table("stat_descriptions").SelectMany(r => (r.Text("block") ?? "").Split('\n')));
        return text;
    }

    List<(string Stat, decimal[] Values)> StatsOf(ClientRow row, Side side) =>
        [.. row.Ints(side.Stats).Take(MostStats).Select((s, i) => (_statIds[s], new[] { (decimal)row.Int(side.Value(i)) }))];

    /// <summary>A passive's row and graph id, for the tests.</summary>
    public (int Row, ushort Graph, bool Atlas, bool Ruthless) At(string key) => _passives[key] is var p
        ? (p.Row, (ushort)_table[p.Row].Int("PassiveSkillGraphId"), p.Atlas, _table[p.Row].Bool("HasHardmodeAlternate")) : default;

    // ---- Writing ----

    /// <summary>The reference files: name and text.</summary>
    public Dictionary<string, string> Write()
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in _passives.Values.GroupBy(p => p.File))
        {
            var text = new StringBuilder("# Written by Item Forge: changes here are lost. To change a passive, copy its [header] and the lines to\n"
                + "# change into a .toml file in the edits folder. Lines left out stay as the game has them.\n");
            // Small ones with one name stand together.
            foreach (var passive in group.OrderBy(p => _table[p.Row].Bool("IsKeystone") ? 0 : _table[p.Row].Bool("IsNotable") ? 1 : 2)
                .ThenBy(p => p.Key == p.Id ? _table[p.Row].Text("Name") : p.Key, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Row))
                text.Append('\n').Append(Write(passive));
            files[group.Key + ".toml"] = text.ToString();
        }
        return files;
    }

    string Write(Passive passive)
    {
        var row = _table[passive.Row];
        string header = "passives." + (passive.Key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ? passive.Key : TomlReader.Quote(passive.Key));
        var text = new StringBuilder($"[{header}]\n").Append(passive.About);
        text.Append($"name = {TomlReader.Quote(row.Text("Name")!)}\n");
        Effects(Side.Game);
        if (row.Text("FlavourText") is { Length: > 0 } flavour) text.Append($"flavor_text = {TomlReader.Quote(Lf(flavour))}\n");
        if (row.Text("Icon_DDSFile") is { Length: > 0 } icon) text.Append($"icon = {TomlReader.Quote(icon)}\n");
        if (row.Bool("HasHardmodeAlternate"))
        {
            text.Append($"[{header}.ruthless]\n");
            if (row.Text(Side.Ruthless.Name) is { Length: > 0 } name) text.Append($"name = {TomlReader.Quote(name)}\n");
            Effects(Side.Ruthless);
        }
        return text.ToString();

        void Effects(Side side)
        {
            var stats = StatsOf(row, side);
            var (lines, rest) = Wording(passive).WordLevels([.. stats.Where(s => s.Values[0] != 0)], 1, 1);
            text.Append(lines.Count == 0 ? "effects = []\n" : $"effects = [\n{string.Concat(lines.Select(l => $"\t{l.Toml},\n"))}]\n");
            if (rest.Count > 0) text.Append($"stats = {{ {string.Join(", ", rest.Select(r => $"{TomlReader.Quote(r)} = {Steps.Show(stats.First(s => s.Stat == r).Values[0])}"))} }}\n");
            if (row.Int(side.Points) is not 0 and var points) text.Append($"points = {points}\n");
        }
    }

    static string Lf(string text) => text.Replace("\r", "").Trim();

    // ---- Reading ----

    Passive? Find(string key, int line, List<ForgeError> errors)
    {
        if (_passives.TryGetValue(key, out var found) || _byId.TryGetValue(key, out found)) return found;
        string snake = Uniques.Snake(key);
        var named = _byName[snake].ToList();
        if (named.Count == 1) return named[0];
        errors.Add(new(named.Count > 1 ? $"{named.Count} passives are named {key}: write the game's id of the one you mean ({string.Join(", ", named.Take(8).Select(p => p.Id))}{(named.Count > 8 ? ", ..." : "")})"
            : _fixed.TryGetValue(key, out string? why) ? $"{key} {why}"
            : $"there is no passive \"{key}\"{Uniques.Near(key, _passives.Keys)}", line));
        return null;
    }

    public ForgedRows? Read(string key, TomlTable entry, int line, List<ForgeError> errors)
    {
        if (Find(key, line, errors) is not { } passive) return null;
        int before = errors.Count;
        var row = _table[passive.Row];
        var cells = new Dictionary<string, object>(StringComparer.Ordinal);
        var keystones = new List<Keystones.Change>();
        Read(entry, Fields, Side.Game);
        Field(entry, "flavor_text", v =>
        {
            string words = Lf(Uniques.Text(v, "flavor_text"));
            if (words != Lf(row.Text("FlavourText") ?? "")) cells["FlavourText"] = words;
        });
        Field(entry, "icon", v =>
        {
            string icon = Uniques.Text(v, "icon").Trim().Replace('\\', '/');
            if (icon == row.Text("Icon_DDSFile")) return;
            cells["Icon_DDSFile"] = _icons.FirstOrDefault(i => i.Equals(icon, StringComparison.OrdinalIgnoreCase))
                ?? throw new ForgeError($"no passive of the game has the icon \"{icon}\"{Uniques.Near(icon, _icons)}", v.Line);
        });
        Field(entry, "ruthless", v =>
        {
            if (v.Value is not TomlTable ruthless) throw new ForgeError($"what it does in Ruthless is written [passives.{key}.ruthless]", v.Line);
            if (!row.Bool("HasHardmodeAlternate")) throw new ForgeError("this passive is the same in Ruthless as in the game, so it has no part of its own for it", v.Line);
            Read(ruthless, RuthlessFields, Side.Ruthless);
        });
        return errors.Count > before ? null : new(passive.Key, cells.Count == 0 ? [] : new() { [(DatTable.Passives.Name, passive.Row)] = cells }) { Keystones = keystones };

        void Field(TomlTable from, string name, Action<TomlValue> read)
        {
            if (!from.Items.TryGetValue(name, out var value)) return;
            try { read(value); } catch (ForgeError e) { errors.Add(e); }
        }

        void Read(TomlTable from, string[] known, Side side)
        {
            foreach (var (name, value) in from.Items)
                if (!known.Contains(name, StringComparer.OrdinalIgnoreCase)) errors.Add(new($"\"{name}\" {Unknown(name, known)}", value.Line));
            Field(from, "name", v =>
            {
                string name = Uniques.Text(v, "name").Trim();
                if (name.Length == 0) throw new ForgeError("name is empty", v.Line);
                if (name != (row.Text(side.Name) ?? "").Trim()) cells[side.Name] = name;
            });
            Field(from, "points", v =>
            {
                if (v.Value is not (long and >= 0 and <= 100)) throw new ForgeError("points is a whole number from 0 to 100", v.Line);
                if ((long)v.Value != row.Int(side.Points)) cells[side.Points] = v.Value;
            });

            var stock = StatsOf(row, side);
            var mistakes = new List<ForgeError>();
            var wanted = Stats(from);
            // Words that are only this passive's own have numbers that no stat holds.
            if (side == Side.Game)
            {
                bool readable = mistakes.Count == 0;
                var own = Own();
                // Some also read as a stat of their own (Mind Over Matter's): the number is the keystone's where it is another one than the game's.
                if (own is not null && (!readable || keystones.Any(k => k.Values.Any(v => v.Rule.Number >= 0 && k.Lines[v.Rule.Line] is not null)))) { mistakes.Clear(); wanted = Stats(own); }
                else
                {
                    keystones.Clear();
                    if (readable) mistakes.Clear();
                }
            }
            errors.AddRange(mistakes);
            if (mistakes.Count > 0) return;

            Dictionary<string, decimal[]> Stats(TomlTable of) => StatReader.Read(Wording(passive), stock, 1, 1, 1, _statRows, "effects", "stats", (name, read) =>
            {
                if (!of.Items.TryGetValue(name, out var value)) return;
                try { read(value); } catch (ForgeError e) { mistakes.Add(e); }
            }, mistakes);

            // The entry with the game's own words in place of the changed ones, or null when it has none of them.
            TomlTable? Own()
            {
                if (from.Items.GetValueOrDefault("effects") is not { Value: List<TomlValue> { Count: > 0 } effects } list) return null;
                var kept = new List<TomlValue>();
                var lines = new HashSet<int>();
                foreach (var (stat, values) in stock)
                    try
                    {
                        if (values[0] == 0 || Wording(passive).FixedText(stat) is not { } text || !Keystones.Read(stat, text, effects, lines, out var others, out var change)) continue;
                        kept.Add(new(text, list.Line));
                        effects = others;
                        if (change is not null) keystones.Add(change);
                    }
                    catch (ForgeError e)
                    {
                        // Says more of those lines than that nothing reads so.
                        mistakes.RemoveAll(m => lines.Contains(m.Line));
                        mistakes.Add(e);
                        return null;
                    }
                if (kept.Count == 0) return null;
                var all = new TomlTable();
                foreach (var (name, value) in from.Items) all.Items[name] = value;
                all.Items["effects"] = new(kept.Concat(effects).ToList(), list.Line);
                return all;
            }
            // A stat the game has with 0 keeps its place; what became 0 goes.
            var now = stock.Where(s => wanted[s.Stat][0] != 0 || s.Values[0] == 0).Select(s => (s.Stat, Value: wanted[s.Stat][0]))
                .Concat(wanted.Where(w => w.Value[0] != 0 && stock.All(s => s.Stat != w.Key)).Select(w => (Stat: w.Key, Value: w.Value[0]))).ToList();
            if (now.Count > MostStats) now.RemoveAll(s => s.Value == 0);
            if (now.Count > MostStats)
            {
                errors.Add(new($"a passive can hold {MostStats} numbers of the game, and these effects need {now.Count} ({string.Join(", ", now.Select(s => s.Stat))})",
                    (from.Items.GetValueOrDefault("effects") ?? from.Items.GetValueOrDefault("stats"))?.Line ?? line));
                return;
            }
            long[] stats = [.. now.Select(s => (long)_statRows[s.Stat])];
            if (!stats.SequenceEqual(row.Ints(side.Stats).Select(s => (long)s))) cells[side.Stats] = stats;
            for (int i = 0; i < MostStats; i++)
            {
                long value = i < now.Count ? (long)now[i].Value : 0;
                // A number the game has without a stat for it stays.
                if (value != row.Int(side.Value(i)) && (i < now.Count || i < stock.Count)) cells[side.Value(i)] = value;
            }
        }
    }

    static string Unknown(string name, string[] known) => name.ToLowerInvariant() switch
    {
        "title" => "is for uniques; a passive has a name",
        "mods" or "modifiers" => "is for uniques; what a passive does is in effects",
        "flavour" or "flavor" or "flavour_text" => "is spelled flavor_text",
        "connections" or "position" or "x" or "y" => "can't change: where a passive is comes from the game's tree file",
        _ => "is not something a passive has" + Uniques.Near(name, known),
    };
}
