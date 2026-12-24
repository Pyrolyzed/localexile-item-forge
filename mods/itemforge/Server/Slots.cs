using System.Text.Encodings.Web;
using System.Text.Json;
using GameServer.Core;

namespace ItemForge;

/// <summary>
/// Effects of the player's own making. The client counts a modifier's stats from its own table and items keep one value for
/// each, so a modifier of the game can't get other stats: items that have it would be misread. Item Forge brings empty rows to
/// the client's Mods table instead (client patch itemforge.datpatch.json), each with a fixed number of stats, and fills one in
/// for every effect that is new. What a row was given to is kept in slots.json: a row with stats in it keeps those, also when
/// the edit is gone, so the items that have it stay as they are.
/// </summary>
public sealed class Slots : IDisposable
{
    const string Prefix = "ItemForgeEffect", Empty = "dummy_stat_display_nothing";
    public const int Most = 8;
    static readonly string Mods = DatTable.Mods.Name;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    sealed record Row(string Id, int At, int Size, ushort Hash);

    /// <summary>What a row holds.</summary>
    /// <param name="Of">Whose effect it is, as in [modifiers.IncreasedLife1].</param>
    /// <param name="Stats">Exactly as many as the row has: the rest are empty ones.</param>
    /// <param name="From">The modifier the rest of the row is like, or null.</param>
    /// <param name="Replaces">Whether it is that modifier, changed, which keeps its place in the game.</param>
    /// <param name="Used">When an edit last had it.</param>
    /// <param name="Hash">What items name it by. The mod installer can give the row another one when more mods come, so it is kept here.</param>
    public sealed record Use(string Id, ushort Hash, string Of, List<StatRange> Stats, string? From, bool Replaces, int Domain, int[] Grants, int[] RuthlessGrants, bool Beyond, long Used);

    readonly string _path, _owner;
    readonly Action<string> _log;
    readonly Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
    readonly Dictionary<string, Use> _uses = new(StringComparer.Ordinal);
    readonly HashSet<string> _active = new(StringComparer.Ordinal), _last = new(StringComparer.Ordinal);
    /// <summary>What every row taken in this reading held before.</summary>
    readonly List<(string Id, Use? Before)> _taken = [];
    /// <summary>What to say of rows that changed hands, with where in <see cref="_taken"/> they did.</summary>
    readonly List<(int At, string Text)> _said = [];
    readonly Dictionary<string, (Use Use, IDisposable Undo)> _registered = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _mods = new(StringComparer.OrdinalIgnoreCase);
    readonly ModText _text;
    readonly bool[] _local;
    Donors? _donors;
    string _saved = "";

    /// <summary>Every stat of the game with its row.</summary>
    public IReadOnlyDictionary<string, int> StatRows { get; }

    public static bool IsSlot(string mod) => mod.StartsWith(Prefix, StringComparison.Ordinal);

    public Slots(string path, string owner, ModText text, Action<string> log)
    {
        (_path, _owner, _text, _log) = (path, owner, text, log);
        var stats = ClientTables.Table("Stats");
        var rows = new Dictionary<string, int>(stats.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var row in stats) rows.TryAdd(row.Text("Id") ?? "", row.Index);
        rows.Remove("");
        StatRows = rows;
        _local = [.. stats.Select(r => r.BoolOrNull("IsLocal") == true)];
        foreach (var row in ClientTables.Table(Mods))
        {
            _mods.TryAdd(row.Text("Id") ?? "", row.Index);
            // How many stats it has is in its id: the merged table can still hold what the last run put in it.
            if (row.Text("Id") is { } id && IsSlot(id) && id.IndexOf('x') is > 0 and var x && int.TryParse(id[Prefix.Length..x], out int size) && size is > 0 and <= Most)
                _rows[id] = new(id, row.Index, size, (ushort)row.Int("HASH16"));
        }
        if (!File.Exists(path)) return;
        try
        {
            _saved = File.ReadAllText(path);
            foreach (var use in JsonSerializer.Deserialize<List<Use>>(_saved, Json) ?? [])
                if (use.Stats.Count > 0 && (!_rows.TryGetValue(use.Id, out var row) || row.Size == use.Stats.Count)) _uses[use.Id] = use;
            KeepHashes();
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or NullReferenceException)
        {
            // The items with these effects would become other ones: better kept aside than written over.
            File.Move(path, path + ".broken", overwrite: true);
            _saved = "";
            log($"slots.json could not be read ({e.Message}) and is now slots.json.broken: items with effects of your own may lose them");
        }
    }

    /// <summary>Gives every row that is in use the hash it had, and the one that has it now another.</summary>
    void KeepHashes()
    {
        var others = ClientTables.Table(Mods).Where(r => !IsSlot(r.Text("Id") ?? "")).Select(r => (ushort)r.Int("HASH16")).ToHashSet();
        foreach (var use in Here.ToList())
        {
            var row = _rows[use.Id];
            if (use.Hash == row.Hash) continue;
            if (use.Hash == 0 || others.Contains(use.Hash))
            {
                _log($"another mod's modifier now has the number items name the effect of {use.Of} by (\"{string.Join(" / ", _text.Word(use.Stats))}\"): items that have it show that mod's modifier");
                _uses[use.Id] = use with { Hash = row.Hash };
                continue;
            }
            if (_rows.Values.FirstOrDefault(r => r.Hash == use.Hash) is { } holder) _rows[holder.Id] = holder with { Hash = row.Hash };
            _rows[use.Id] = row with { Hash = use.Hash };
        }
        // Giving one its number back can take it from another.
        foreach (var use in Here.ToList()) if (use.Hash != _rows[use.Id].Hash) _uses[use.Id] = use with { Hash = _rows[use.Id].Hash };
    }

    // ---- One reading of the edits ----

    /// <summary>Takes back everything, before what the game has is read.</summary>
    public void Begin()
    {
        foreach (var (_, undo) in _registered.Values) undo.Dispose();
        _registered.Clear();
        _last.Clear();
        _last.UnionWith(_active);
        _active.Clear();
        _taken.Clear();
        _said.Clear();
        _donors ??= new(Program.Items.Mods, _text);
    }

    /// <summary>Where the reading is, for <see cref="Back"/>.</summary>
    public int Mark => _taken.Count;

    /// <summary>Gives back the rows taken since <paramref name="mark"/>: their entry has a mistake.</summary>
    public void Back(int mark)
    {
        for (int i = _taken.Count - 1; i >= mark; i--)
        {
            var (id, before) = _taken[i];
            if (before is null) _uses.Remove(id); else _uses[id] = before;
            _active.Remove(id);
        }
        _taken.RemoveRange(mark, _taken.Count - mark);
        _said.RemoveAll(s => s.At >= mark);
        // Making a unique registered them.
        foreach (string id in _registered.Keys.Where(id => !_uses.TryGetValue(id, out var use) || !ReferenceEquals(use, _registered[id].Use)).ToList())
        {
            _registered[id].Undo.Dispose();
            _registered.Remove(id);
        }
    }

    /// <summary>Whether any row holds an effect.</summary>
    public bool Any => Here.Any();

    public bool IsLocal(string stat) => StatRows.TryGetValue(stat, out int row) && _local[row];

    /// <summary>Gives these stats a row, the one they had before if they did.</summary>
    /// <param name="of">Whose effect it is.</param>
    /// <param name="from">The modifier the row is like in all else.</param>
    /// <param name="replaces">Whether it is that modifier, changed.</param>
    /// <param name="beyond">Whether what the modifier does besides its stats and skills (an aura, a monster left behind) stays.</param>
    public Use Take(string of, IReadOnlyList<StatRange> stats, int domain, string? from, bool replaces, bool beyond, int line)
    {
        if (_rows.Count == 0) throw new ForgeError("this needs a new effect, and the client has none of Item Forge's rows for those: install Item Forge again with Waypoint, with LECE on, and restart LocalExile", line);
        var kept = stats.Where(s => s is not { Min: 0, Max: 0 }).DefaultIfEmpty(new(Empty, 0, 0)).ToList();
        if (kept.Count > Most) throw new ForgeError($"these are {kept.Count} stats, and a modifier has {Most} at most", line);
        string[] names = [.. kept.Select(s => s.Stat)];
        var mine = _uses.Values.Where(u => u.Of == of && _rows.ContainsKey(u.Id) && !_active.Contains(u.Id)).ToList();
        string? id = mine.FirstOrDefault(u => Names(u).SequenceEqual(names))?.Id;
        // A row that is free, or the one no edit had for the longest time.
        id ??= _rows.Values.Where(r => r.Size >= kept.Count && !_uses.ContainsKey(r.Id)).OrderBy(r => r.Size).ThenBy(r => r.Id, StringComparer.Ordinal).FirstOrDefault()?.Id;
        if (id is null && _uses.Values.Where(u => _rows.TryGetValue(u.Id, out var r) && r.Size >= kept.Count && !_active.Contains(u.Id))
            .OrderBy(u => _last.Contains(u.Id)).ThenBy(u => u.Used).ThenBy(u => _rows[u.Id].Size).FirstOrDefault() is { } old)
        {
            id = old.Id;
            _said.Add((_taken.Count, $"every row for effects of {kept.Count} stat(s) is taken: {of} gets that of {old.Of}, so items with \"{string.Join(" / ", _text.Word(old.Stats))}\" change"));
        }
        if (id is null) throw new ForgeError($"there are no rows left for effects of {kept.Count} stat(s)", line);
        while (kept.Count < _rows[id].Size) kept.Add(new(Empty, 0, 0));
        var source = from is null ? null : Program.Items.Mods.ById(from);
        var (grants, ruthless) = _donors!.Grants(kept, source);
        var use = new Use(id, _rows[id].Hash, of, kept, source?.Id, replaces && source is not null, domain, grants, ruthless, beyond, DateTime.UtcNow.Ticks);
        // The time alone is no reason to write the file again, more than once a day.
        if (_uses.TryGetValue(id, out var before) && Same(before, use) && use.Used - before.Used < TimeSpan.TicksPerDay) use = before;
        _taken.Add((id, before));
        _uses[id] = use;
        _active.Add(id);
        return use;
    }

    static IEnumerable<string> Names(Use use) => use.Stats.Select(s => s.Stat).Where((s, i) => i == 0 || s != Empty);

    static bool Same(Use a, Use b) => a.Of == b.Of && a.Stats.SequenceEqual(b.Stats) && a.From == b.From && a.Replaces == b.Replaces && a.Domain == b.Domain
        && a.Grants.SequenceEqual(b.Grants) && a.RuthlessGrants.SequenceEqual(b.RuthlessGrants) && a.Beyond == b.Beyond;

    public int RowOf(Use use) => _rows[use.Id].At;

    /// <summary>The effects that take the place of one of the game's modifiers, by that modifier's row.</summary>
    public Dictionary<int, Use> Replacing() => _active.Select(a => _uses[a]).Where(u => u.Replaces).Where(u => _mods.ContainsKey(u.From!)).ToDictionary(u => _mods[u.From!]);

    /// <summary>The effects with a row of the client's: those of the edits and those of earlier ones.</summary>
    IEnumerable<Use> Here => _uses.Values.Where(u => _rows.ContainsKey(u.Id));

    /// <summary>What worn items grant skills by: the server works it out only when told to.</summary>
    public string Granting => string.Join(' ', Here.Where(u => u.Grants.Length > 0 || (u.Replaces && _active.Contains(u.Id)))
        .OrderBy(u => u.Id, StringComparer.Ordinal).Select(u => $"{u.Id}{(_active.Contains(u.Id) ? "!" : "")}:{string.Join(',', u.Grants)}"));

    /// <summary>Remembers what every row was given to.</summary>
    public void Save()
    {
        foreach (var (_, text) in _said) _log(text);
        _said.Clear();
        string now = JsonSerializer.Serialize(_uses.Values.OrderBy(u => u.Id, StringComparer.Ordinal), Json);
        if (now == _saved || (_uses.Count == 0 && _saved.Length == 0)) return;
        File.WriteAllText(_path + ".tmp", now);
        File.Move(_path + ".tmp", _path, overwrite: true);
        _saved = now;
    }

    // ---- The server ----

    /// <summary>Gives the server every effect that takes no modifier's place; one it has already stays.</summary>
    public void Register()
    {
        foreach (var use in Here.Where(u => !(u.Replaces && _active.Contains(u.Id))).ToList())
        {
            if (_registered.TryGetValue(use.Id, out var there))
            {
                if (ReferenceEquals(there.Use, use)) continue;
                there.Undo.Dispose();
            }
            _registered[use.Id] = (use, ModCatalog.RegisterOverlay(_owner, Mod(use)));
        }
    }

    /// <summary>An effect as the server's modifier, which nothing rolls.</summary>
    public ModCatalog.Mod Mod(Use use)
    {
        var row = _rows[use.Id];
        var stock = use.From is null ? null : Program.Items.Mods.ById(use.From);
        return With(stock is null ? new(row.At, use.Id, row.Hash, "", use.Domain, 3, 1, []) : stock with { Row = row.At, Id = use.Id, SpawnWeights = [], GenerationWeights = [] }, use);
    }

    /// <summary>A modifier with the stats of an effect, and so what items name it by: the server's saves have its id, the client the hash.</summary>
    public ModCatalog.Mod With(ModCatalog.Mod mod, Use use) => mod with
    {
        Id = use.Id, Hash = _rows[use.Id].Hash,
        Stats = [.. use.Stats.Select(s => new ModCatalog.ModStat((uint)StatRows.GetValueOrDefault(s.Stat, StatRows[Empty]) + 1, s.Min, s.Max, IsLocal(s.Stat)) { Scalable = Scalable(s.Stat) })],
        Ranges = new ModRangeProvider(),
        GrantedEffects = use.Grants.Length, GrantedEffectLevels = use.Grants, RuthlessGrantedEffectLevels = use.RuthlessGrants,
        BuffTemplate = use.Beyond ? mod.BuffTemplate : null, MonsterOnDeath = use.Beyond ? mod.MonsterOnDeath : "",
    };

    /// <summary>The game's modifier in the row of the effect that took its place: the items that have it keep it.</summary>
    public ModCatalog.Mod Old(ModCatalog.Mod stock, Use use) => stock with { Row = _rows[use.Id].At, SpawnWeights = [], GenerationWeights = [] };

    static bool Scalable(string stat) => ClientTables.Table("Stats").First("Id", stat)?.BoolOrNull("IsScalable") ?? true;

    // ---- The client ----

    /// <summary>The client's Mods table with each filled row made like the modifier it comes from.</summary>
    public byte[] Copied(byte[] table) => DatTable.Mods.Copy(table, Here.Select(u => (_rows[u.Id].At, u.Id, u.From is not null && _mods.TryGetValue(u.From, out int row) ? row : (int?)null)), DatTable.ModIdentity, DatTable.ModLists);

    /// <summary>What goes into the filled rows then.</summary>
    /// <param name="mods">The changes of the game's own modifiers: an effect that replaces one has its new name too.</param>
    public ForgedRows Cells(IReadOnlyDictionary<int, Dictionary<string, object>>? mods)
    {
        var rows = new SortedDictionary<(string, int), Dictionary<string, object>>();
        foreach (var use in Here)
        {
            var cells = rows[(Mods, _rows[use.Id].At)] = new(StringComparer.Ordinal) { ["HasHardmodeStatValues"] = 0L };
            if (use.From is null) (cells["Domain"], cells["GenerationType"], cells["Level"], cells["Name"]) = ((long)use.Domain, 3L, 1L, "");
            else if (use.Replaces && _active.Contains(use.Id) && _mods.TryGetValue(use.From, out int of) && mods?.GetValueOrDefault(of) is { } changed)
                foreach (var (column, value) in changed) cells[column] = value;
            for (int i = 0; i < Most; i++)
            {
                cells[$"StatsKey{i + 1}"] = i < use.Stats.Count ? (long)StatRows.GetValueOrDefault(use.Stats[i].Stat, StatRows[Empty]) : -1L;
                foreach (string kind in new[] { "", "Hardmode" })
                    (cells[$"Stat{i + 1}Min{kind}"], cells[$"Stat{i + 1}Max{kind}"]) = i < use.Stats.Count ? ((long)use.Stats[i].Min, (long)use.Stats[i].Max) : (0L, 0L);
            }
            cells["GrantedEffectsPerLevelKeys"] = use.Grants.Select(g => (long)g).ToArray();
            cells["GrantedEffectRuthless"] = use.RuthlessGrants.Select(g => (long)g).ToArray();
            if (!use.Beyond) (cells["BuffTemplate1"], cells["BuffTemplate2"], cells["MonsterOnDeath"]) = (-1L, Array.Empty<long>(), "");
        }
        // The table this goes into has the installer's hashes.
        if (rows.Count > 0)
            foreach (var row in _rows.Values)
                (rows.TryGetValue((Mods, row.At), out var cells) ? cells : rows[(Mods, row.At)] = new(StringComparer.Ordinal))["HASH16"] = (long)row.Hash;
        return new("slots", rows);
    }

    public void Dispose()
    {
        foreach (var (_, undo) in _registered.Values) undo.Dispose();
        _registered.Clear();
    }

    /// <summary>
    /// The skills and supports a stat stands for. A modifier that grants one names it apart from its stats, so an effect with such
    /// a stat takes that from a modifier of the game with the same one.
    /// </summary>
    sealed class Donors
    {
        sealed record Donor(ModCatalog.Mod Mod, List<StatRange> Says);

        readonly Dictionary<string, List<Donor>> _byStat = new(StringComparer.Ordinal);
        readonly ModText _text;
        Dictionary<(int Effect, int Level), int>? _levels;

        public Donors(ModCatalog mods, ModText text)
        {
            _text = text;
            var having = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var mod in mods.All)
            {
                if (IsSlot(mod.Id) || !Modifiers.IsItemDomain(mod.Domain)) continue;
                var says = Says(mod);
                foreach (var stat in says) having[stat.Stat] = having.GetValueOrDefault(stat.Stat) + 1;
                if (mod.GrantedEffectLevels.Count == 0) continue;
                foreach (var stat in says) (_byStat.TryGetValue(stat.Stat, out var list) ? list : _byStat[stat.Stat] = []).Add(new(mod, says));
            }
            // Some modifiers have a skill and a common stat, as life: that stat doesn't stand for the skill.
            foreach (string common in _byStat.Where(s => s.Value.Count * 2 < having[s.Key]).Select(s => s.Key).ToList()) _byStat.Remove(common);
        }

        List<StatRange> Says(ModCatalog.Mod mod) => [.. Uniques.Ranges(mod, null, false).Where(s => s is not { Min: 0, Max: 0 } && _text.Described(s.Stat))];

        public (int[] Usual, int[] Ruthless) Grants(IReadOnlyList<StatRange> stats, ModCatalog.Mod? from)
        {
            var left = stats.Where(s => s is not { Min: 0, Max: 0 }).DistinctBy(s => s.Stat).ToDictionary(s => s.Stat, StringComparer.Ordinal);
            List<int> usual = [], ruthless = [];
            if (from is { GrantedEffectLevels.Count: > 0 } && Says(from) is var own && own.All(s => left.ContainsKey(s.Stat))) Add(new(from, own));
            foreach (var stat in stats)
                if (left.ContainsKey(stat.Stat) && _byStat.TryGetValue(stat.Stat, out var donors)
                    && donors.Where(d => d.Says.All(s => left.ContainsKey(s.Stat))).OrderByDescending(d => d.Says.Count)
                        .ThenBy(d => d.Says.Sum(s => Math.Abs((long)s.Max - left[s.Stat].Max) + Math.Abs((long)s.Min - left[s.Stat].Min))).FirstOrDefault() is { } best) Add(best);
            return ([.. usual.Distinct()], [.. ruthless.Distinct()]);

            void Add(Donor donor)
            {
                usual.AddRange(donor.Mod.GrantedEffectLevels.Select(row => AtLevel(row, donor)));
                ruthless.AddRange(donor.Mod.RuthlessGrantedEffectLevels.Select(row => AtLevel(row, donor)));
                foreach (var stat in donor.Says) left.Remove(stat.Stat);
            }

            // "Grants Level 20 ...": the number is the level of the skill, so another number is another of its levels.
            int AtLevel(int row, Donor donor)
            {
                var table = ClientTables.Table("GrantedEffectsPerLevel");
                if (row < 0 || row >= table.Count) return row;
                int level = table[row].Int("Level");
                if (donor.Says.FirstOrDefault(s => s.Max == level && left.ContainsKey(s.Stat)) is not { Stat: not null } said || left[said.Stat].Max == level) return row;
                if (_levels is null)
                {
                    _levels = new(table.Count);
                    foreach (var at in table) if (at.IntOrNull("GrantedEffect") is { } effect) _levels.TryAdd((effect, at.Int("Level")), at.Index);
                }
                return table[row].IntOrNull("GrantedEffect") is { } of && _levels.TryGetValue((of, left[said.Stat].Max), out int found) ? found : row;
            }
        }
    }
}
