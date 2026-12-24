using GameServer.Core;

namespace ItemForge;

using Rows = IReadOnlyDictionary<string, Dictionary<int, Dictionary<string, object>>>;

/// <summary>
/// Gives the server the changed modifiers, base items and scarabs. The first two are laid over the game's, so items, drops and
/// crafting use them at once; the map device is made again with the changed scarabs, the crafting bench with the changed modifiers.
/// </summary>
public sealed class ServerItems(string owner) : IDisposable
{
    static readonly string Mods = DatTable.Mods.Name;
    const string Items = "BaseItemTypes", Fragments = "MapFragmentMods";
    static readonly string[] BaseTables = [Items, .. DatTable.Bases.Select(t => t.Name).Where(t => t != Fragments)];
    /// <summary>All that a catalog of base items is made from.</summary>
    static readonly string[] MadeFrom = [.. BaseTables, DatTable.Buffs.Name];

    readonly Swap<MapDevice> _device = new(() => Game.MapDevices, d => Game.MapDevices = d);
    readonly Swap<BenchCrafting> _bench = new(() => Program.Bench, b => Program.Bench = b);
    string _benchOf = "";
    readonly List<IDisposable> _registered = [], _ruthless = [];
    Rows _changes = new Dictionary<string, Dictionary<int, Dictionary<string, object>>>();
    ItemCatalog? _ruthlessFor;
    // The catalogs with the changed base tables, which take a second to make, and what they were made from.
    (string Of, ItemCatalog? Usual, ItemCatalog? Ruthless) _made = ("", null, null);
    string _deviceOf = "";
    IDisposable? _drops;
    readonly FlaskStats _flaskStats = new(owner);
    Slots? _slots;
    Dictionary<int, Slots.Use> _replaced = [];
    string _granting = "";
    volatile IReadOnlyDictionary<string, double> _weights = new Dictionary<string, double>();

    /// <summary>Takes away every change of modifiers and base items: before reading what the game has.</summary>
    public void Clear()
    {
        foreach (var one in _registered.Concat(_ruthless)) one.Dispose();
        _registered.Clear();
        _ruthless.Clear();
        _ruthlessFor = null;
    }

    /// <param name="changes">By table and row, the new value of each changed column.</param>
    public void Apply(Rows changes, Slots? slots = null)
    {
        Clear();
        var replaced = slots?.Replacing() ?? [];
        bool any = _changes.Count + changes.Count + _replaced.Count + replaced.Count > 0 || slots?.Any == true || (slots?.Granting ?? "") != _granting;
        changes = Keeping(changes, replaced, slots);
        (_changes, _slots, _replaced) = (changes, slots, replaced);
        slots?.Register();
        // All are made before the first is registered: after each one the catalog is put together again when it is next asked.
        changes.TryGetValue(Mods, out var mods);
        var overlays = (mods?.Where(m => !replaced.ContainsKey(m.Key)) ?? []).Select(m => Program.Items.Mods.Row(m.Key) is { } stock ? Changed(stock, m.Value, "") : null).OfType<ModCatalog.Mod>().ToList();
        // One with other stats has another id and hash, which new items get: what picks by row, as all that rolls, finds it. The game's one keeps
        // those that the items there are name it by, and takes the other's row.
        foreach (var (row, use) in replaced)
            if (Program.Items.Mods.Row(row) is { } stock)
                overlays.AddRange([slots!.With(mods?.GetValueOrDefault(row) is { } cells ? Changed(stock, cells, "") : stock, use), slots.Old(stock, use)]);
        foreach (var mod in overlays) _registered.Add(ModCatalog.RegisterOverlay(owner, mod));
        Bases(Program.Items, false, _registered);
        Look();
        // The bench holds its modifiers as they were when it was made.
        string crafted = mods is null && replaced.Count == 0 ? "" : System.Text.Json.JsonSerializer.Serialize(mods) + System.Text.Json.JsonSerializer.Serialize(replaced);
        if (crafted != _benchOf)
        {
            _benchOf = crafted;
            _bench.To(crafted.Length == 0 ? null : () => new(Program.Items, Program.Rolls));
        }

        string now = changes.TryGetValue(Fragments, out var fragments) ? System.Text.Json.JsonSerializer.Serialize(fragments) : "";
        if (now != _deviceOf)
        {
            _deviceOf = now;
            using var _ = now.Length == 0 ? null : ClientTables.Use(Tables([Fragments]));
            _device.To(now.Length == 0 ? null : () => MapDevice.Load("data", row => Program.Items.Row(row)?.Hash, Program.Items));
        }

        var bases = ClientTables.Table(Items);
        _weights = changes.TryGetValue(Scarabs.Drops, out var drops)
            ? drops.ToDictionary(d => bases[d.Key].Text("Id")!, d => (double)d.Value[Scarabs.Weight], StringComparer.Ordinal) : new Dictionary<string, double>();
        if (_weights.Count > 0) _drops ??= GameEvents.Drops.Add(owner, drop =>
        {
            foreach (var (id, factor) in _weights) drop.Weights.Items[id] = drop.Weights.Item(id) * factor;
        });
        else { _drops?.Dispose(); _drops = null; }
        _flaskStats.Apply(!changes.TryGetValue(DatTable.Buffs.Name, out var buffs) ? [] : ClientTables.Table("Flasks")
            .Where(f => f.IntOrNull("BuffDefinitionsKey") is { } buff && buffs.ContainsKey(buff) && f.IntOrNull("BaseItemTypesKey") is not null)
            .Select(f => Made(false).Row(f.Int("BaseItemTypesKey")) is { } flask ? Made(false).UtilityFlaskOf(flask) : null).OfType<UtilityFlasks.Utility>());
        // What worn items grant is worked out from the modifiers once.
        if ((slots?.Granting ?? "") is var granting && granting != _granting)
        {
            _granting = granting;
            if (Game.Supports is not null) Game.LoadWornGrantedSkillsData();
        }
        // What characters wear counts at once.
        if (any) ServerGems.WorkOutAgain(owner);
    }

    /// <summary>The changes with the implicits that [bases] gives in words still saying that, when [modifiers] gives such a modifier other stats.</summary>
    Rows Keeping(Rows changes, Dictionary<int, Slots.Use> replaced, Slots? slots)
    {
        const string Implicits = "Implicit_ModsKeys";
        if (replaced.Count == 0 || !changes.TryGetValue(Items, out var bases)) return changes;
        return new Dictionary<string, Dictionary<int, Dictionary<string, object>>>(changes, StringComparer.Ordinal)
        {
            [Items] = bases.ToDictionary(b => b.Key, b => !b.Value.TryGetValue(Implicits, out var rows) ? b.Value
                : new Dictionary<string, object>(b.Value, StringComparer.Ordinal) { [Implicits] = ((long[])rows).Select(r => replaced.TryGetValue((int)r, out var use) ? slots!.RowOf(use) : r).ToArray() }),
        };
    }

    /// <summary>Gives the Ruthless catalog the changes too once the game has loaded it.</summary>
    public void Look()
    {
        if (Game.HardModeItems is not { } items || ReferenceEquals(items, _ruthlessFor)) return;
        foreach (var one in _ruthless) one.Dispose();
        _ruthless.Clear();
        _ruthlessFor = items;
        if (_changes.TryGetValue(Mods, out var mods))
        {
            // For modifiers with numbers of their own there: the shared ones hide those.
            var table = ClientTables.Table(Mods);
            foreach (var changed in mods.Where(m => !_replaced.ContainsKey(m.Key) && table[m.Key].BoolOrNull("HasHardmodeStatValues") == true)
                .Select(m => items.Mods.Row(m.Key) is { } mod ? Changed(mod with
                {
                    Stats = [.. mod.Stats.Select((s, i) => s with { Min = table[m.Key].Int($"Stat{i + 1}MinHardmode"), Max = table[m.Key].Int($"Stat{i + 1}MaxHardmode") })],
                }, m.Value, "Hardmode") : null).OfType<ModCatalog.Mod>().ToList())
                _ruthless.Add(items.Mods.Register(owner, changed));
        }
        Bases(items, true, _ruthless);
        if (_changes.Count > 0) ServerGems.WorkOutAgain(owner);
    }

    static ModCatalog.Mod Changed(ModCatalog.Mod mod, Dictionary<string, object> cells, string of)
    {
        var tags = ClientTables.Table("Tags");
        int Whole(string column, int stock) => cells.TryGetValue(column, out var value) ? (int)(long)value : stock;
        IReadOnlyList<(string, int)> Weights(string column, IReadOnlyList<(string Tag, int Weight)> stock)
        {
            if (!cells.TryGetValue(column + "_Values", out var values)) return stock;
            long[] keys = cells.TryGetValue(column + "_TagsKeys", out var changed) ? (long[])changed
                : [.. ClientTables.Table(Mods)[mod.Row].Ints(column + "_TagsKeys").Select(k => (long)k)];
            return [.. keys.Zip((long[])values, (tag, weight) => (tags[(int)tag].Text("Id") ?? "", (int)weight))];
        }
        bool numbers = cells.Keys.Any(c => c.StartsWith("Stat", StringComparison.Ordinal));
        return mod with
        {
            Name = cells.TryGetValue("Name", out var name) ? (string)name : mod.Name,
            Level = Whole("Level", mod.Level),
            MaxLevel = Whole("MaxLevel", mod.MaxLevel),
            Stats = numbers ? [.. mod.Stats.Select((s, i) => s with { Min = Whole($"Stat{i + 1}Min{of}", s.Min), Max = Whole($"Stat{i + 1}Max{of}", s.Max) })] : mod.Stats,
            // The world database can have ranges of its own, which would win over these.
            Ranges = numbers ? new ModRangeProvider() : mod.Ranges,
            SpawnWeights = Weights("SpawnWeight", mod.SpawnWeights),
            GenerationWeights = Weights("GenerationWeight", mod.GenerationWeights),
        };
    }

    ClientTable[] Tables(IEnumerable<string> changed)
    {
        var edited = changed.Where(_changes.ContainsKey).Select(n => DatTable.Bases.Concat(DatTable.Gems).Append(DatTable.Buffs).First(t => t.Name == n))
            .Select(t => (t.Name, Rows: t.ForServer(_changes[t.Name]))).Where(t => t.Rows.Count > 0)
            .ToDictionary(t => t.Name, t => ServerGems.Changed(ClientTables.Table(t.Name), t.Rows));
        return [.. ClientTables.Names.Select(n => edited.GetValueOrDefault(n) ?? ClientTables.Table(n))];
    }

    /// <summary>Registers every base item that changed or has a changed implicit modifier: it holds its modifiers as they were. That
    /// goes for a Ruthless catalog made while there were changes too, which has those for good: once they are gone, its base
    /// items get the game's modifiers this way, under a name that outlives the mod.</summary>
    void Bases(ItemCatalog items, bool ruthless, List<IDisposable> registered)
    {
        var bases = ClientTables.Table(Items);
        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var changed = new Dictionary<int, Dictionary<string, object>>();
        foreach (string name in BaseTables)
        {
            if (!_changes.TryGetValue(name, out var rows)) continue;
            if (ids.Count == 0) foreach (var row in bases) ids.TryAdd(row.Text("Id") ?? "", row.Index);
            foreach (var (at, cells) in rows)
                // The name is only the client's.
                if (cells.Keys.Any(c => c != "Name") && ItemForge.Bases.BaseRow(ClientTables.Table(name)[at], ids) is { } row)
                {
                    if (!changed.TryGetValue(row, out var all)) changed[row] = all = new(StringComparer.Ordinal);
                    foreach (var (column, value) in cells) all[column] = value;
                }
        }
        bool Old(ModCatalog.Mod mod) => items.Mods.Row(mod.Row) is { } now && !ReferenceEquals(now, mod);
        var made = changed.Count == 0 ? null : Made(ruthless);
        foreach (var type in items.All.ToList())
        {
            bool own = changed.TryGetValue(type.Row, out var cells);
            if (!own && !(type.Implicits?.Any(Old) == true || type.TalismanEnchants.Any(Old))) continue;
            var basis = own && made!.Row(type.Row) is { } built ? built : type;
            // Another mod's base item of the same kind hides the changed one.
            if (own) basis = basis with
            {
                DropLevel = cells!.TryGetValue("DropLevel", out var level) ? (int)(long)level : basis.DropLevel,
                MaxCharges = cells.TryGetValue(ruthless ? "MaxCharges2" : "MaxCharges", out var charges) ? (int)(long)charges : basis.MaxCharges,
                Implicits = cells.TryGetValue("Implicit_ModsKeys", out var keys) ? [.. ((long[])keys).Select(k => items.Mods.Row((int)k)).OfType<ModCatalog.Mod>()] : basis.Implicits,
            };
            var now = basis with
            {
                Implicits = basis.Implicits is { } implicits ? [.. implicits.Select(m => items.Mods.Row(m.Row) ?? m)] : null,
                TalismanEnchants = [.. basis.TalismanEnchants.Select(m => items.Mods.Row(m.Row) ?? m)],
            };
            var undo = items.Register(ruthless && !own && _changes.Count == 0 ? owner + ".stock" : owner, now, !own ? null : new(Requirements: made!.Requirements(basis), Defences: made.Defences(basis),
                WeaponCritical: made.WeaponCritical(basis), ShieldBlock: made.ShieldBlock(basis), Flask: made.FlaskOf(basis),
                UtilityFlask: made.UtilityFlaskOf(basis), Tincture: made.TinctureOf(basis)));
            if (!ruthless || own || _changes.Count > 0) registered.Add(undo);
        }
    }

    ItemCatalog Made(bool ruthless)
    {
        string of = System.Text.Json.JsonSerializer.Serialize(MadeFrom.Where(_changes.ContainsKey).ToDictionary(t => t, t => _changes[t]));
        if (_made.Of != of) _made = (of, null, null);
        if ((ruthless ? _made.Ruthless : _made.Usual) is { } there) return there;
        using var _ = ClientTables.Use(Tables(MadeFrom));
        var made = new ItemCatalog("data", hardMode: ruthless);
        _made = ruthless ? _made with { Ruthless = made } : _made with { Usual = made };
        return made;
    }

    public void Dispose()
    {
        Apply(new Dictionary<string, Dictionary<int, Dictionary<string, object>>>());
        Clear();
        _flaskStats.Dispose();
    }
}
