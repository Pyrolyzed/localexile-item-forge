using System.Text;
using GameServer.Core;

namespace ItemForge;

/// <summary>
/// Writes the choices of the skill tree's masteries as TOML and turns edited TOML back into rows of the game's
/// PassiveSkillMasteryEffects table, which holds what each choice does.
/// </summary>
public sealed class Masteries
{
    /// <summary>The most stats a choice can have: the table has a value for so many.</summary>
    const int MostStats = 3;

    public static readonly string[] Fields = ["effects", "stats"];

    sealed record Choice(string Key, int Row, string Group, string About);

    readonly ClientTable _table = ClientTables.Table(DatTable.Masteries.Name);
    readonly Dictionary<string, Choice> _choices = new(StringComparer.OrdinalIgnoreCase);
    readonly string[] _statIds;
    readonly Dictionary<string, int> _statRows = new(StringComparer.Ordinal);
    readonly ModText _text;

    public IReadOnlyCollection<string> Keys => _choices.Keys;

    /// <param name="read">A client description file's text by its name, or null when it isn't there.</param>
    public Masteries(Func<string, string?> read)
    {
        _statIds = [.. ClientTables.Table("Stats").Select(r => r.Text("Id") ?? "")];
        for (int i = 0; i < _statIds.Length; i++) _statRows.TryAdd(_statIds[i], i);
        _text = ModText.OfClient(Passives.TextFiles[0], read, ClientTables.Table("stat_descriptions").SelectMany(r => (r.Text("block") ?? "").Split('\n')));

        // A group's name is that of its masteries on the tree ("Life Mastery"), the one on the tree the game has now first.
        var passives = ClientTables.Table(DatTable.Passives.Name);
        var onTree = ClientTables.TableOrEmpty("passive_graph_group_nodes").Select(r => r.Int("id")).ToHashSet();
        var names = passives.Where(r => r.IntOrNull("MasteryGroup") is not null && r.Text("Name") is { Length: > 0 })
            .OrderBy(r => onTree.Contains(r.Int("PassiveSkillGraphId")) ? 0 : 1)
            .GroupBy(r => r.Int("MasteryGroup")).ToDictionary(g => g.Key, g => g.First().Text("Name")!);
        var shown = passives.Where(r => r.IntOrNull("MasteryGroup") is not null && onTree.Contains(r.Int("PassiveSkillGraphId")))
            .Select(r => r.Int("MasteryGroup")).ToHashSet();

        foreach (var group in ClientTables.Table("PassiveSkillMasteryGroups"))
        {
            string name = names.GetValueOrDefault(group.Index) ?? $"{group.Text("Id")} Mastery";
            int[] effects = group.Ints("MasteryEffects");
            for (int i = 0; i < effects.Length; i++)
            {
                if (effects[i] < 0 || effects[i] >= _table.Count) continue;
                string key = _table[effects[i]].Text("Id") ?? "";
                if (key.Length == 0 || _choices.ContainsKey(key)) continue;
                string about = $"# {name}, choice {i + 1} of {effects.Length}." + (shown.Contains(group.Index) ? "" : " No mastery on the tree the game has now offers it.") + "\n";
                _choices[key] = new(key, effects[i], name, about);
            }
        }
    }

    List<(string Stat, decimal[] Values)> StatsOf(ClientRow row) =>
        [.. row.Ints("Stats").Take(MostStats).Select((s, i) => (_statIds[s], new[] { (decimal)row.Int($"Stat{i + 1}Value") }))];

    /// <summary>A choice's row, for the tests.</summary>
    public int At(string key) => _choices[key].Row;

    // ---- Writing ----

    /// <summary>The reference file: name and text.</summary>
    public Dictionary<string, string> Write()
    {
        var text = new StringBuilder("# Written by Item Forge: changes here are lost. To change a mastery's choice, copy its [header] and the lines to\n"
            + "# change into a .toml file in the edits folder. Lines left out stay as the game has them.\n");
        foreach (var group in _choices.Values.GroupBy(c => c.Group).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            text.Append($"\n# ==== {group.Key} ====\n");
            foreach (var choice in group.OrderBy(c => c.Row)) text.Append('\n').Append(Write(choice));
        }
        return new() { ["masteries.toml"] = text.ToString() };
    }

    string Write(Choice choice)
    {
        var row = _table[choice.Row];
        string header = "masteries." + (choice.Key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ? choice.Key : TomlReader.Quote(choice.Key));
        var text = new StringBuilder($"[{header}]\n").Append(choice.About);
        var stats = StatsOf(row);
        var (lines, rest) = _text.WordLevels([.. stats.Where(s => s.Values[0] != 0)], 1, 1);
        text.Append(lines.Count == 0 ? "effects = []\n" : $"effects = [\n{string.Concat(lines.Select(l => $"\t{l.Toml},\n"))}]\n");
        if (rest.Count > 0) text.Append($"stats = {{ {string.Join(", ", rest.Select(r => $"{TomlReader.Quote(r)} = {Steps.Show(stats.First(s => s.Stat == r).Values[0])}"))} }}\n");
        if (row.IntOrNull("GrantedEffect") is not null) text.Append("# It also grants a skill, which stays.\n");
        return text.ToString();
    }

    /// <summary>
    /// The edited choices as the client shows them: what the server gives, so after <see cref="PassiveTree.MasteryStatsHook"/>,
    /// through which another mod multiplies the masteries (Pyro's Tweaks). Its table for the client has the game's choices
    /// multiplied, and these go over it.
    /// </summary>
    public Dictionary<int, Dictionary<string, object>> Shown(IReadOnlyDictionary<int, Dictionary<string, object>> rows)
    {
        var shown = new Dictionary<int, Dictionary<string, object>>();
        foreach (var (index, cells) in rows)
        {
            var row = _table[index];
            long[] ids = cells.TryGetValue("Stats", out var edited) ? (long[])edited : [.. row.Ints("Stats").Select(s => (long)s)];
            List<(uint Key, int Value)> stats = [.. ids.Take(MostStats).Select((id, i) => ((uint)id + 1,
                (int)(cells.TryGetValue($"Stat{i + 1}Value", out var value) ? (long)value : row.Int($"Stat{i + 1}Value"))))];
            var given = new PassiveTree.MasteryEffect(index, (ushort)row.Int("HASH16"), row.Text("Id") ?? "", stats).Stats;
            // What has no place in the row stays as written.
            if (given.Count > MostStats || given.Any(g => g.Key == 0 || g.Key > _statIds.Length)) given = stats;
            var now = new Dictionary<string, object>(cells, StringComparer.Ordinal);
            long[] keys = [.. given.Select(g => (long)g.Key - 1)];
            if (!keys.SequenceEqual(ids)) now["Stats"] = keys;
            for (int i = 0; i < MostStats; i++)
                if (i < given.Count || now.ContainsKey($"Stat{i + 1}Value")) now[$"Stat{i + 1}Value"] = i < given.Count ? (long)given[i].Value : 0L;
            shown[index] = now;
        }
        return shown;
    }

    // ---- Reading ----

    public ForgedRows? Read(string key, TomlTable entry, int line, List<ForgeError> errors)
    {
        if (!_choices.TryGetValue(key, out var choice))
        {
            errors.Add(new($"there is no mastery choice \"{key}\": they go by the game's id, as in ../reference/masteries{Uniques.Near(key, _choices.Keys)}", line));
            return null;
        }
        int before = errors.Count;
        var row = _table[choice.Row];
        foreach (var (name, value) in entry.Items)
            if (!Fields.Contains(name, StringComparer.OrdinalIgnoreCase))
                errors.Add(new($"\"{name}\" " + (name.ToLowerInvariant() is "name" or "icon" or "points" or "flavor_text"
                    ? "belongs to the mastery on the tree, which can't be changed: a choice has effects and stats"
                    : "is not something a mastery choice has" + Uniques.Near(name, Fields)), value.Line));

        var stock = StatsOf(row);
        var wanted = StatReader.Read(_text, stock, 1, 1, 1, _statRows, "effects", "stats", Field, errors);
        if (errors.Count > before) return null;
        var now = stock.Where(s => wanted[s.Stat][0] != 0 || s.Values[0] == 0).Select(s => (s.Stat, Value: wanted[s.Stat][0]))
            .Concat(wanted.Where(w => w.Value[0] != 0 && stock.All(s => s.Stat != w.Key)).Select(w => (Stat: w.Key, Value: w.Value[0]))).ToList();
        if (now.Count > MostStats) now.RemoveAll(s => s.Value == 0);
        if (now.Count > MostStats)
        {
            errors.Add(new($"a mastery choice can hold {MostStats} numbers of the game, and these effects need {now.Count} ({string.Join(", ", now.Select(s => s.Stat))})",
                (entry.Items.GetValueOrDefault("effects") ?? entry.Items.GetValueOrDefault("stats"))?.Line ?? line));
            return null;
        }
        var cells = new Dictionary<string, object>(StringComparer.Ordinal);
        long[] stats = [.. now.Select(s => (long)_statRows[s.Stat])];
        if (!stats.SequenceEqual(row.Ints("Stats").Select(s => (long)s))) cells["Stats"] = stats;
        for (int i = 0; i < MostStats; i++)
        {
            long value = i < now.Count ? (long)now[i].Value : 0;
            if (value != row.Int($"Stat{i + 1}Value") && (i < now.Count || i < stock.Count)) cells[$"Stat{i + 1}Value"] = value;
        }
        return new(choice.Key, cells.Count == 0 ? [] : new() { [(DatTable.Masteries.Name, choice.Row)] = cells });

        void Field(string name, Action<TomlValue> read)
        {
            if (!entry.Items.TryGetValue(name, out var value)) return;
            try { read(value); } catch (ForgeError e) { errors.Add(e); }
        }
    }
}
