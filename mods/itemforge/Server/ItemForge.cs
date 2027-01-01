using System.Text.Encodings.Web;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace ItemForge;

/// <summary>
/// The server half of Item Forge. It writes every unique, gem, passive, modifier and base item the server knows to data/mods/itemforge/reference/ and
/// reads the player's changes from data/mods/itemforge/edits/*.toml: at start, when a file changes and when another mod
/// changes its uniques. One with a mistake stays as the game has it. The mistakes the client half shows go to
/// data/mods/itemforge/client.json, what the client shows itself to its tables (<see cref="ClientTexts"/>) and, for
/// passives, to client/passives.json, which the client half reads.
/// </summary>
public sealed class ItemForgeMod : IMod, IDisposable
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly Lock _gate = new();
    readonly List<IDisposable> _registered = [];
    IModContext _mod = null!;
    string _folder = "", _filesSeen = "";
    long _uniquesSeen = -1, _modsSeen = -1;
    ModText? _text;
    ClientTexts _client = null!;
    readonly ServerGems _serverGems = new();
    Gems? _gems;
    string _gemTexts = "", _gemsApplied = "";
    readonly ServerPassives _serverPassives = new();
    Passives? _passives;
    Masteries? _masteries;
    BaseStats? _baseStats;
    ServerBaseStats? _serverBaseStats;
    ServerKeystones? _serverKeystones;
    string _passiveTexts = "", _passivesApplied = "";
    string? _passivesToTell, _passivesFailed;
    ServerItems _serverItems = null!;
    Slots? _slots;
    ServerAttributes? _serverAttributes;
    ServerItemTypes? _serverItemTypes;
    readonly JewelLimits _jewelLimits = new();
    ItemTypes? _itemTypes;
    Modifiers? _modifiers;
    Bases? _bases;
    Scarabs? _scarabs;
    Attributes? _attributes;
    string? _modifierTexts;
    /// <summary>The reference files still to be written, by kind: it takes seconds, so not while the server starts.</summary>
    readonly SortedDictionary<string, Action> _toWrite = new(StringComparer.Ordinal);
    Action? _tell;
    bool _legacy;
    Timer? _timer;
    volatile bool _stopped;

    /// <summary>The level requirement of an edited unique, by its name word and base type.</summary>
    volatile Dictionary<(uint Word, uint Base), int> _levels = [];
    Func<Item, int>? _levelBefore, _levelOurs;

    /// <summary>The flavour text of every unique, by its art.</summary>
    volatile IReadOnlyDictionary<ushort, ushort> _flavours = new Dictionary<ushort, ushort>();
    Func<Item, ushort>? _flavourBefore, _flavourOurs;

    string Edits => Path.Combine(_folder, "edits");

    public void Load(IModContext mod)
    {
        _mod = mod;
        _folder = Path.GetFullPath(Path.Combine("data", "mods", mod.Manifest.Id));
        Directory.CreateDirectory(Edits);
        _client = new(Path.GetFullPath("Client"), Path.Combine(_folder, "client"), line => mod.Log($"Item Forge: {line}"));
        WriteIfChanged(Path.Combine(Edits, "example.toml.txt"), ExampleFile.Text);

        _levelBefore = Item.LevelRequirementOf;
        _levelOurs = LevelOf;
        Item.LevelRequirementOf = _levelOurs;
        _flavourBefore = Item.FlavourTextHashOf;
        _flavourOurs = FlavourOf;
        Item.FlavourTextHashOf = _flavourOurs;
        if (_client.Left()) ReadAgain();
        _serverBaseStats = new(mod.Manifest.Id);
        _serverAttributes = new(mod.Manifest.Id);
        _serverKeystones = new(mod.Manifest.Id);
        _serverItems = new(mod.Manifest.Id);
        _serverItemTypes = new(mod.Manifest.Id);
        Check();
        _timer = new(_ => Check(), null, 2000, 2000);
        AppDomain.CurrentDomain.ProcessExit += PutTablesBack;
    }

    /// <summary>The last run was cut off, so the server started with its changes in the tables that mods share. They are put back and read again,
    /// or what an edit did would count as the game's own.</summary>
    void ReadAgain()
    {
        _client.Write(new Dictionary<string, Func<byte[], byte[]>>());
        try
        {
            MergedContentLoader.Load(areas: GameServer.Core.Accounts.ModAreas.On)?.Apply();
            _mod.Log("Item Forge: LocalExile was cut off last time. If you took back a change of another mod's modifier since, restart it once more");
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { _mod.Log($"Item Forge: the shared tables could not be read again: {e.Message}"); }
    }

    /// <summary>The server stops without taking its mods down, and the tables of the client's that mods share are not this one's to keep.</summary>
    void PutTablesBack(object? sender, EventArgs e)
    {
        lock (_gate) if (!_stopped) _client.Write(new Dictionary<string, Func<byte[], byte[]>>());
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= PutTablesBack;
        _stopped = true;
        _timer?.Dispose();
        lock (_gate)
        {
            Clear();
            _serverItems?.Dispose();
            _slots?.Dispose();
            _serverAttributes?.Dispose();
            _serverItemTypes?.Dispose();
            _jewelLimits.Dispose();
            _client.Write(new Dictionary<string, Func<byte[], byte[]>>());
            if (_passivesApplied.Length > 0) _serverPassives.Apply(new Dictionary<string, Dictionary<int, Dictionary<string, object>>>());
            _serverBaseStats?.Dispose();
            _serverKeystones?.Dispose();
            TellClient([]);
            if (_gemsApplied.Length > 0) _serverGems.Apply(new Dictionary<string, Dictionary<int, Dictionary<string, object>>>(), _mod.Manifest.Id);
        }
        _levels = [];
        if (ReferenceEquals(Item.LevelRequirementOf, _levelOurs)) Item.LevelRequirementOf = _levelBefore;
        if (ReferenceEquals(Item.FlavourTextHashOf, _flavourOurs)) Item.FlavourTextHashOf = _flavourBefore;
    }

    /// <summary>The client shows a flavour text only when the item names it. The server's own look-up by art is off as
    /// soon as any mod answers here for its item alone, so an item no mod answers for is looked up again.</summary>
    ushort FlavourOf(Item item) => _flavourBefore?.Invoke(item) is > 0 and var hash ? hash
        : item.Rarity == ItemRarity.Unique && item.Identified ? _flavours.GetValueOrDefault(item.VisualIdentity) : (ushort)0;

    int LevelOf(Item item)
    {
        var levels = _levels;
        if (levels.Count > 0 && item.Rarity == ItemRarity.Unique)
            foreach (uint word in item.NameWords)
                if (levels.TryGetValue((word, item.TypeHash), out int level)) return level;
        return _levelBefore?.Invoke(item) ?? 0;
    }

    void Clear()
    {
        foreach (var overlay in _registered) overlay.Dispose();
        _registered.Clear();
    }

    static readonly string[] TextFiles = [.. Gems.TextFiles.Concat(Passives.TextFiles).Concat(ModTexts.TextFiles).Distinct()];

    /// <summary>Reads everything again when a file, a unique or a modifier changed since the last time.</summary>
    void Check()
    {
        if (_stopped || !_gate.TryEnter()) return;
        try
        {
            if (_stopped) return;
            string edits = string.Join('\n', EditFiles().Select(f => $"{f.FullName} {f.LastWriteTimeUtc.Ticks} {f.Length}"));
            // A mod that multiplies the masteries changes their tooltips.
            string files = edits + _client.Stamp() + _client.TextStamp(TextFiles) + PassiveTree.MasteryStatsHookRevision;
            long uniques = UniquesRevision, mods = ModCatalog.OverlayRevision;
            bool game = uniques != _uniquesSeen || mods != _modsSeen;
            if (!game && files == _filesSeen && !_client.Again)
            {
                Tell();
                TellPassives();
                _serverGems.Look();
                _serverPassives.Look();
                _serverItems.Look();
                _jewelLimits.Look();
                // Its modifier counts as a change of the game's: not one to read everything again for.
                if (_serverItemTypes?.Look() == true) _modsSeen = ModCatalog.OverlayRevision;
                if (_toWrite.Count > 0)
                {
                    var (kind, write) = _toWrite.First();
                    _toWrite.Remove(kind);
                    try { write(); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // Once more after the others, as when an editor had the file.
                        if (!kind.StartsWith('~')) _toWrite["~" + kind] = write;
                        _mod.Log($"Item Forge: the reference of {kind.TrimStart('~')} could not be written: {e.Message}");
                    }
                }
                return;
            }
            try { Apply(game); }
            finally
            {
                // Our own overlays and tables moved these too.
                (_filesSeen, _uniquesSeen, _modsSeen) = (edits + _client.Stamp() + _client.TextStamp(TextFiles)
                    + PassiveTree.MasteryStatsHookRevision, UniquesRevision, ModCatalog.OverlayRevision);
            }
        }
        catch (Exception e)
        {
            _mod.Log($"Item Forge: {e}");
            Tell([$"the edits could not be used: {e.Message} The server log says more"]);
        }
        finally { _gate.Exit(); }
    }

    /// <summary>Leaves the mistakes for the pop-up at the main menu.</summary>
    void Tell(List<string> mistakes)
    {
        try { WriteIfChanged(Path.Combine(_folder, "client.json"), JsonSerializer.Serialize(new { errors = mistakes }, Json)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _mod.Log($"Item Forge: {e.Message}"); }
    }

    static long UniquesRevision => UniqueCatalog.OverlayRevision + GameDataCatalog.Revision;

    IEnumerable<FileInfo> EditFiles() => new DirectoryInfo(Edits).EnumerateFiles("*.toml", SearchOption.AllDirectories)
        .OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase);

    void Apply(bool gameChanged)
    {
        Clear();
        _serverItems.Clear();
        _slots?.Begin();
        var items = Program.Items;
        var catalog = new UniqueCatalog(items);
        _text ??= new(StatDescriptions.Load());
        if (_slots is null)
        {
            _slots = new(Path.Combine(_folder, "slots.json"), _mod.Manifest.Id, _text, line => _mod.Log($"Item Forge: {line}"));
            _slots.Begin();
        }
        var uniques = new Uniques(items, catalog, [.. catalog.All], _text, _slots);
        if (!_legacy) _toWrite["legacy"] = CopyLegacy;
        _legacy = true;
        if (gameChanged) uniques.Remember();
        if (gameChanged) _toWrite["uniques"] = () => WriteReference("uniques", uniques.Write(), uniques.Stock.Count);
        _flavours = uniques.FlavourByArt;
        if (_itemTypes is null)
        {
            var types = _itemTypes = new(items, Program.Rolls);
            _toWrite["item types"] = () => WriteReference("item_types", types.Write(), types.Keys.Count, "types of items");
        }

        if (_client.TextStamp(Passives.TextFiles) is var words && words != _passiveTexts)
        {
            _passiveTexts = words;
            _passives = Passives.TextFiles.Any(f => _client.Text(f) is null) ? null : new(_client.Text);
            _masteries = _passives is null ? null : new(_client.Text);
            _baseStats = _passives is null ? null : new(_client.Text);
            _attributes = _baseStats is null ? null : new(_baseStats);
            if (_passives is not null) _toWrite["passives"] = () =>
            {
                WriteReference("passives", _passives.Write(), _passives.Keys.Count);
                WriteReference("masteries", _masteries!.Write(), _masteries.Keys.Count, "mastery choices");
                WriteReference("player", _baseStats!.Write(), 1, "base stats");
                WriteReference("attributes", _attributes!.Write(), Attributes.Keys.Count());
            };
        }
        if (_client.TextStamp(Gems.TextFiles) is var texts && texts != _gemTexts)
        {
            _gemTexts = texts;
            _gems = Gems.TextFiles.Any(f => _client.Text(f) is null) ? null : new(_client.Text, uniques.ModifiersOn());
            if (_gems is not null) _toWrite["gems"] = () =>
            {
                WriteReference("gems", _gems.Write(), _gems.Keys.Count);
                WriteReference(Gems.ItemSkills, _gems.WriteItemSkills(), _gems.ItemSkillKeys.Count, "skills of items");
            };
        }
        if (_client.TextStamp(ModTexts.TextFiles) is var modifierTexts && modifierTexts != _modifierTexts)
        {
            _modifierTexts = modifierTexts;
            var modifiers = _modifiers = new(new ModTexts(_text, _client.Text), _slots, uniques.ModifiersOn(), Bases.AllImplicits());
            var bases = _bases = new(items, modifiers, _text, _slots);
            var scarabs = _scarabs = new(modifiers, _slots);
            _toWrite["bases"] = () => WriteReference("bases", bases.Write(), bases.Keys.Count, "base items");
            _toWrite["modifiers"] = () => WriteReference(Modifiers.ForItems, modifiers.Write(maps: false), modifiers.Count);
            _toWrite["modifiers of maps"] = () => WriteReference(Modifiers.ForMaps, modifiers.Write(maps: true), modifiers.MapCount, "map modifiers");
            _toWrite["scarabs"] = () => WriteReference("scarabs", scarabs.Write(), scarabs.Keys.Count, "scarabs and fragments");
        }

        var (ready, edited, grants, attributes, itemTypes, mistakes) = ReadEdits(new(uniques, _gems, _passives, _masteries, _baseStats, _attributes, _modifiers, _bases, _scarabs, _itemTypes, _slots), Edits, EditFiles());
        List<ForgedRows> Of(params string[] kinds) => [.. edited.Where(e => kinds.Contains(e.Kind)).Select(e => e.Rows)];
        List<ForgedRows> itemSkills = Of(Gems.ItemSkills), gems = [.. Of("gems"), .. itemSkills], passives = Of("passives", "masteries"), things = Of("modifiers", "map_modifiers", "bases", "scarabs");
        // Some uniques have ranges of their own for a modifier.
        var thingTables = Tables(things);
        var replaced = _slots.Replacing();
        _slots.Save();
        if (thingTables.TryGetValue(DatTable.Mods.Name, out var rolled) || replaced.Count > 0)
        {
            rolled ??= [];
            for (int i = 0; i < ready.Count; i++)
            {
                if (uniques.Stock.TryGetValue(ready[i].Key, out var stock) && uniques.WithoutRanges(ready[i].Definition, stock, rolled, replaced, ready[i].ByWords) is { } without) ready[i] = ready[i] with { Definition = without };
                ready[i] = uniques.Following(ready[i].Foulborn is null ? ready[i] with { Foulborn = uniques.FoulbornWith(ready[i].Definition, replaced) } : ready[i], uniques.Stock.GetValueOrDefault(ready[i].Key), replaced);
            }
            var edits = ready.Select(r => r.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, stock) in uniques.Stock)
                if (!edits.Contains(key) && uniques.Following(key, stock, rolled, replaced) is { } following)
                {
                    _registered.Add(UniqueCatalog.RegisterOverlay(_mod.Manifest.Id, following.Definition));
                    // Uniques of one name share these.
                    if (!ready.Any(r => r.Foulborn is not null && r.Definition.Name == stock.Name) && ServerHooks.RegisterFoulborn(_mod.Manifest.Id, following) is { } swaps) _registered.Add(swaps);
                }
        }
        var levels = new Dictionary<(uint, uint), int>();
        var flavour = new SortedDictionary<uint, string>();
        var titles = new SortedDictionary<uint, string>();
        foreach (var made in ready)
        {
            _registered.Add(UniqueCatalog.RegisterOverlay(_mod.Manifest.Id, made.Definition));
            if (ServerHooks.RegisterFoulborn(_mod.Manifest.Id, made) is { } swaps) _registered.Add(swaps);
            string baseId = made.Definition.BaseTypeId;
            // The moved item's own entry, never dropped: currency finds an item's rolls by its name and base.
            if (made.BaseTypeId is { } moved)
            {
                _registered.Add(UniqueCatalog.RegisterOverlay(_mod.Manifest.Id,
                    made.Definition with { BaseTypeId = moved, Variants = null, EncounterOnly = true }));
                baseId = moved;
            }
            if (made.LevelRequirement is { } level && catalog.NameWord(made.Definition) is { } word && items.Find(baseId) is { } type)
                levels[(word, type.Hash)] = level;
            if (made.Flavour is { } text) flavour[text.Hash] = text.Text;
            if (made.Title is { } title) titles[title.Word] = title.Text;
        }
        _levels = levels;
        Tell(mistakes);
        // Jewels of one name count together, whatever their base.
        var limits = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var of in ready.Where(r => r.Limit is not null).GroupBy(r => r.Definition.Name))
        {
            limits[of.Key] = of.Max(r => r.Limit!.Value);
            if (of.Select(r => r.Limit).Distinct().Count() > 1) _mod.Log($"Item Forge: warning: every {of.Key} counts for one limit, so all have the highest given, {limits[of.Key]}");
        }
        _jewelLimits.Apply(limits);

        var changes = new Dictionary<string, Func<byte[], byte[]>>();
        if (titles.Count > 0) changes[TextTable.Words.Name] = _client.Texts(TextTable.Words, titles);
        if (flavour.Count > 0) changes[TextTable.Flavour.Name] = _client.Texts(TextTable.Flavour, flavour);
        if (limits.Count > 0) changes[JewelLimits.Table] = JewelLimits.Shown(limits);
        var tables = Tables(gems);
        var shownTables = Tables([.. gems, .. things, .. attributes.Select(TextOf), .. ShownRolls(uniques, ready, thingTables.GetValueOrDefault(DatTable.Mods.Name), replaced), _slots.Cells(thingTables.GetValueOrDefault(DatTable.Mods.Name))]);
        foreach (var table in DatTable.Gems.Concat(DatTable.Bases).Append(DatTable.Mods).Append(DatTable.Buffs).Append(DatTable.ClientStrings))
            if (shownTables.TryGetValue(table.Name, out var rows)) changes[table.Name] = original => table.Replace(table == DatTable.Mods ? _slots.Copied(original) : original, rows);
        var passiveTables = Tables(passives);
        if (passiveTables.TryGetValue(DatTable.Masteries.Name, out var choices))
        {
            var shown = _masteries!.Shown(choices);
            changes[DatTable.Masteries.Name] = original => DatTable.Masteries.Replace(original, shown);
        }
        // Two passives can have one keystone, changed alike.
        List<Keystones.Change> keystones = [.. passives.SelectMany(p => p.Keystones).DistinctBy(k => k.Keystone)];
        _client.Write(changes, keystones);
        _serverItems.Apply(thingTables, _slots);
        _serverAttributes?.Apply(attributes);
        _serverItemTypes?.Apply(itemTypes);
        // Building the catalogs takes a second, so only when a gem or weapon changed.
        if (thingTables.TryGetValue(DatTable.WeaponTypes.Name, out var weapons)) tables[DatTable.WeaponTypes.Name] = weapons;
        string now = tables.Count == 0 ? "" : JsonSerializer.Serialize(tables);
        if (now != _gemsApplied)
        {
            _serverGems.Apply(tables, _mod.Manifest.Id);
            _gemsApplied = now;
        }
        var nodes = passiveTables.GetValueOrDefault(DatTable.Passives.Name) ?? [];
        TellClient(nodes);
        now = passiveTables.Count == 0 ? "" : JsonSerializer.Serialize(passiveTables);
        if (now != _passivesApplied)
        {
            _serverPassives.Apply(passiveTables);
            _passivesApplied = now;
        }
        _serverBaseStats?.Apply(grants);
        _serverKeystones?.Apply(keystones);
        var gemLevels = tables.GetValueOrDefault("GrantedEffectsPerLevel") ?? [];
        _tell = () => TellEvryBuild(grants, attributes, gemLevels);
        Tell();
        int choiceCount = passives.Count(p => p.Changes.Keys.Any(k => k.Table == DatTable.Masteries.Name));
        _mod.Log($"Item Forge: {ready.Count} unique(s), {gems.Count - itemSkills.Count} gem(s), {itemSkills.Count} skill(s) of items, {passives.Count - choiceCount} passive(s), {choiceCount} mastery choice(s)"
            + $", {Of("modifiers", "map_modifiers").Count} modifier(s), {Of("bases").Count} base item(s), {Of("scarabs").Count} scarab(s), {attributes.Count} attribute(s), {itemTypes.Count} type(s) of items "
            + $"and {grants.Count} part(s) of [player] changed, {mistakes.Count} mistake(s)");
        foreach (string mistake in mistakes) _mod.Log($"Item Forge: {mistake}");
        foreach (string warning in edited.SelectMany(e => e.Rows.Warnings).Concat(uniques.Warnings)) _mod.Log($"Item Forge: warning: {warning}");
    }

    /// <summary>What the client says about a changed attribute.</summary>
    static ForgedRows TextOf(Attributes.Changed changed) => new(changed.Key, ClientTables.Table(DatTable.ClientStrings.Name).Where(r => r.Text("Id") == changed.TextId).Take(1)
        .Aggregate(new SortedDictionary<(string, int), Dictionary<string, object>>(), (rows, row) => { rows[(DatTable.ClientStrings.Name, row.Index)] = new() { ["Text"] = changed.Text }; return rows; }));

    /// <summary>What the client shows a modifier of an edited unique to roll between, where only that unique has it. The server
    /// needs no change for these: the unique itself says what it rolls.</summary>
    static IEnumerable<ForgedRows> ShownRolls(Uniques uniques, List<ForgedUnique> ready, Dictionary<int, Dictionary<string, object>>? changed,
        Dictionary<int, Slots.Use> replaced)
    {
        var have = uniques.Stock.Values.SelectMany(d => Uniques.ModifiersOf(d).Distinct(StringComparer.OrdinalIgnoreCase)).GroupBy(m => m, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var mods = ClientTables.Table(DatTable.Mods.Name);
        foreach (var made in ready)
            foreach (var rolls in (made.Definition.Ranges ?? []).GroupBy(r => r.Mod))
            {
                // Affixes and implicits are on other items too.
                if (have.GetValueOrDefault(rolls.Key) > 1 || rolls.Select(r => r.Implicit).Distinct().Count() > 1 || uniques.RowOf(rolls.Key) is not { } row || row >= mods.Count
                    || mods[row].Int("GenerationType") != 3 || changed?.ContainsKey(row) == true || replaced.ContainsKey(row)) continue;
                if (rolls.Any(r => r.Implicit)) continue;
                var cells = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var roll in rolls)
                    foreach (string of in mods[row].BoolOrNull("HasHardmodeStatValues") == true ? new[] { "", "Hardmode" } : [""])
                        (cells[$"Stat{roll.Stat + 1}Min{of}"], cells[$"Stat{roll.Stat + 1}Max{of}"]) = ((long)Math.Min(roll.Min, roll.Max), (long)Math.Max(roll.Min, roll.Max));
                yield return new(made.Key, new() { [(DatTable.Mods.Name, row)] = cells });
            }
    }

    /// <summary>Leaves the changed passives for the client half, by the passive's id the new value of each changed column, and puts them in
    /// the client's files (<see cref="PassiveFiles"/>).</summary>
    void TellClient(Dictionary<int, Dictionary<string, object>> nodes)
    {
        var table = nodes.Count == 0 ? null : ClientTables.Table(DatTable.Passives.Name);
        _passivesToTell = table is null ? "" : JsonSerializer.Serialize(nodes.OrderBy(n => n.Key).ToDictionary(n => table[n.Key].Text("Id")!, n => n.Value), Json);
        _passivesFailed = null;
        TellPassives();
    }

    /// <summary>Tries what <see cref="TellClient"/> left, and again at each look until it worked: the client may have a file open.</summary>
    void TellPassives()
    {
        if (_passivesToTell is not { } text) return;
        string folder = Path.Combine(_folder, "client"), path = Path.Combine(folder, "passives.json"), failed;
        try
        {
            Directory.CreateDirectory(folder);
            if (text.Length == 0) File.Delete(path);
            else WriteIfChanged(path, text);
            failed = string.Join("; ", PassiveFiles.Write(Path.GetFullPath(Path.Combine("Client", "Mods")), folder));
        }
        catch (Exception e) { failed = e.Message; }
        if (failed.Length == 0) _passivesToTell = null;
        else if (failed != _passivesFailed) _mod.Log($"Item Forge: the client's passive tables could not be written yet: {failed}");
        _passivesFailed = failed;
    }

    /// <summary>Writes evryBuild's file, and again until it worked. Everything is applied by then, so what goes wrong is no
    /// mistake in the edits.</summary>
    void Tell()
    {
        if (_tell is null) return;
        try { _tell(); _tell = null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Open elsewhere: at the next look.
        catch (Exception e) { _tell = null; _mod.Log($"Item Forge: evrybuild.json could not be written: {e.Message}"); }
    }

    /// <summary>The columns of a gem's levels that the server only keeps worked out.</summary>
    static readonly string[] Costs = ["CostMultiplier", "CostTypes", "CostAmounts"];

    /// <summary>What the server's catalogs don't say, for the mod evryBuild Sync, which passes it on to the build planner: what
    /// characters get, and what gems cost. No file when nothing of it is changed.</summary>
    void TellEvryBuild(IReadOnlyList<BaseStats.Grant> grants, IReadOnlyList<Attributes.Changed> attributes, Dictionary<int, Dictionary<string, object>> levels)
    {
        string path = Path.Combine(_folder, "evrybuild.json");
        var costs = levels.Select(l => (l.Key, Cells: l.Value.Where(c => Costs.Contains(c.Key)).ToDictionary(c => c.Key, c => c.Value))).Where(l => l.Cells.Count > 0).OrderBy(l => l.Key)
            .ToDictionary(l => l.Key, l => l.Cells);
        if (grants.Count + attributes.Count + costs.Count == 0) { if (File.Exists(path)) File.Delete(path); return; }
        static object[] StatsOf((uint Key, int Value)[] stats) => [.. stats.Select(s => new object[] { Program.Stats.Name(s.Key), s.Value })];
        var classes = ClientTables.Table("Characters");
        WriteIfChanged(path, JsonSerializer.Serialize(new
        {
            player = grants.Select(g => new { @class = g.Class is { } row ? classes[row].Text("Name") : null, ascendancies = g.Ascendancies?.Order(StringComparer.Ordinal), stats = StatsOf(g.Stats) }),
            attributes = attributes.ToDictionary(a => a.Key, a => a.Rates.ToDictionary(r => r.Key, r => new[] { r.Value.Gain, r.Value.Per })),
            attributeStats = attributes.SelectMany(a => a.More.Select(m => new { attribute = a.Key, per = m.Per, stats = StatsOf(m.Stats) })),
            skillLevels = costs,
        }, Json));
    }

    /// <summary>The changed cells of every gem or passive, by table and row.</summary>
    public static Dictionary<string, Dictionary<int, Dictionary<string, object>>> Tables(IEnumerable<ForgedRows> gems) =>
        gems.SelectMany(g => g.Changes).GroupBy(c => c.Key.Table).ToDictionary(t => t.Key, t => t.GroupBy(c => c.Key.Row)
            .ToDictionary(r => r.Key, r => r.SelectMany(c => c.Value).DistinctBy(c => c.Key).ToDictionary(c => c.Key, c => c.Value)));

    /// <summary>What reads each kind of thing.</summary>
    /// <param name="Gems">null before the client half has kept the game's description files, as <paramref name="Passives"/>,
    /// <paramref name="Masteries"/>, <paramref name="BaseStats"/> and <paramref name="Attributes"/>.</param>
    public sealed record Readers(Uniques Uniques, Gems? Gems, Passives? Passives, Masteries? Masteries, BaseStats? BaseStats, Attributes? Attributes,
        Modifiers? Modifiers, Bases? Bases, Scarabs? Scarabs, ItemTypes ItemTypes, Slots? Slots = null);

    /// <summary>Everything edited without a mistake, and every mistake as "file, line n: what".</summary>
    /// <param name="Rows">What changes in the game's tables, by the section it was read from.</param>
    /// <param name="Grants">The base stats of [player].</param>
    /// <param name="ItemTypes">How many affixes the changed types of items can have.</param>
    public sealed record AllEdits(List<ForgedUnique> Uniques, List<(string Kind, ForgedRows Rows)> Rows, List<BaseStats.Grant> Grants, List<Attributes.Changed> Attributes,
        List<ItemTypes.Limits> ItemTypes, List<string> Mistakes);

    delegate ForgedRows? ReadRows(string key, TomlTable fields, int line, List<ForgeError> errors);

    static readonly Dictionary<string, string> Sections = new(StringComparer.OrdinalIgnoreCase)
    {
        ["uniques"] = "a unique", ["gems"] = "a gem", [Gems.ItemSkills] = "a skill only items give", ["passives"] = "a passive", ["masteries"] = "a mastery's choice", ["modifiers"] = "an item's modifier",
        ["map_modifiers"] = "a map's modifier", ["bases"] = "a base item", ["item_types"] = "a type of items", ["scarabs"] = "a scarab", ["attributes"] = "an attribute", ["player"] = "the characters' own stats",
    };

    static ReadRows Safe(ReadRows read) => (key, fields, line, errors) => Guard(() => read(key, fields, line, errors), line, errors);

    /// <summary>What an entry makes, or null and a mistake for what nobody thought of: one entry never takes the others with it.</summary>
    static T? Guard<T>(Func<T?> read, int line, List<ForgeError> errors) where T : class
    {
        try { return read(); }
        catch (OverflowException) { errors.Add(new("a number in it is too big", line)); }
        catch (Exception e) when (e is not ForgeError) { errors.Add(new($"it can't be read: {e.Message}", line)); }
        return null;
    }

    public static AllEdits ReadEdits(Readers readers, string folder, IEnumerable<FileInfo> files)
    {
        var edits = new AllEdits([], [], [], [], [], []);
        var cells = new Dictionary<(string, int, string), (string Of, string Value)>();
        var from = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var titles = new Dictionary<uint, string>();
        ReadRows? Reader(string kind) => kind switch
        {
            "gems" => readers.Gems is { } gems ? Safe(gems.Read) : null,
            Gems.ItemSkills => readers.Gems is { } skills ? Safe(skills.ReadItemSkill) : null,
            "passives" => readers.Passives is { } passives ? Safe(passives.Read) : null,
            "masteries" => readers.Masteries is { } masteries ? Safe(masteries.Read) : null,
            Modifiers.ForItems or Modifiers.ForMaps => readers.Modifiers is { } modifiers ? Safe((key, fields, line, errors) => modifiers.Read(kind, key, fields, line, errors)) : null,
            "bases" => readers.Bases is { } bases ? Safe(bases.Read) : null,
            "scarabs" => readers.Scarabs is { } scarabs ? Safe(scarabs.Read) : null,
            _ => null,
        };
        foreach (var file in files)
        {
            string name = Path.GetRelativePath(folder, file.FullName);
            var errors = new List<ForgeError>();
            try
            {
                foreach (var (section, value) in TomlReader.Parse(File.ReadAllText(file.FullName)).Items)
                {
                    string kind = section.ToLowerInvariant();
                    if (!Sections.TryGetValue(kind, out string? what) || value.Value is not TomlTable table)
                    {
                        errors.Add(new($"\"{section}\" is not known here: a file has "
                            + string.Join(", ", Sections.Select(s => $"[{s.Key}{(s.Key == "player" ? "" : ".its_name")}] for {s.Value}")), value.Line));
                        continue;
                    }
                    var read = Reader(kind);
                    if (kind == "player" ? readers.BaseStats is null : kind == "attributes" ? readers.Attributes is null : kind is not ("uniques" or "item_types") && read is null)
                    {
                        errors.Add(new($"{kind} can be changed once the game has started with this version of Item Forge; it counts from the next start on", value.Line));
                        continue;
                    }
                    if (kind == "player")
                    {
                        // Each part once, as an item: [player] or [player.marauder] in two files is a mistake in the second.
                        foreach (var part in Guard(() => readers.BaseStats!.Read(table, value.Line, errors), value.Line, errors) ?? [])
                            if (!from.TryAdd(part.Key, name)) errors.Add(new($"[{part.Key}] is also in {from[part.Key]}, which is used", value.Line));
                            else edits.Grants.Add(part);
                        continue;
                    }
                    foreach (var (key, entry) in table.Items)
                    {
                        string full = kind == "uniques" ? key : $"{kind}.{key}";
                        // An entry with a mistake gives back the rows it took for its effects.
                        int mark = readers.Slots?.Mark ?? 0;
                        if (entry.Value is not TomlTable fields) errors.Add(new($"{what} is written [{section}.{key}]", entry.Line));
                        else if (!from.TryAdd(full, name)) errors.Add(new($"{key} is also changed in {from[full]}, which is used", entry.Line));
                        else if (kind == "attributes")
                        {
                            if (Guard(() => readers.Attributes!.Read(key, fields, entry.Line, errors), entry.Line, errors) is { } attribute) edits.Attributes.Add(attribute);
                        }
                        else if (kind == "item_types")
                        {
                            if (Guard(() => readers.ItemTypes.Read(key, fields, entry.Line, errors), entry.Line, errors) is { } limits) edits.ItemTypes.Add(limits);
                        }
                        else if (read is not null)
                        {
                            if (read(key, fields, entry.Line, errors) is not { } changed) { readers.Slots?.Back(mark); continue; }
                            // A few things share a table's row: a Vaal gem and its other versions, two base items with one implicit. A passive has two names.
                            var mine = changed.Changes.SelectMany(c => c.Value.Select(v => (Cell: (c.Key.Table, c.Key.Row, v.Key), Value: JsonSerializer.Serialize(v.Value)))).ToList();
                            // A modifier can't get other numbers here and other stats there.
                            string mods = DatTable.Mods.Name;
                            foreach (int row in changed.Changes.Where(c => c.Key.Table == mods && c.Value.Keys.Any(k => k.StartsWith("Stat", StringComparison.Ordinal))).Select(c => c.Key.Row))
                                mine.Add(((mods, row, "effects"), "its own"));
                            mine.AddRange(changed.Keystones.Select(k => ((DatTable.Passives.Name, -1, k.Keystone), string.Join('\n', k.Values.Select(v => $"{v.Rule.Line} {v.Rule.Number} {v.Value}")))));
                            if (changed.Replaced is { } gone) mine.Add(((mods, gone, "effects"), key));
                            if (mine.FirstOrDefault(m => cells.TryGetValue(m.Cell, out var other) && other.Value != m.Value) is { Value: not null } clash)
                            {
                                errors.Add(new($"{key} shares its {clash.Cell.Key} with {cells[clash.Cell].Of}, which is changed differently", entry.Line));
                                readers.Slots?.Back(mark);
                            }
                            else
                            {
                                foreach (var (cell, text) in mine) cells.TryAdd(cell, (key, text));
                                edits.Rows.Add((kind, changed));
                            }
                        }
                        else if (Guard(() => readers.Uniques.Read(key.ToLowerInvariant(), fields, entry.Line, errors), entry.Line, errors) is { } made)
                        {
                            int kept = edits.Uniques.Count;
                            // Uniques of one name share its text in the client.
                            if (made.Title is { } title && !titles.TryAdd(title.Word, title.Text) && titles[title.Word] != title.Text)
                                errors.Add(new($"another unique of the same name already has the title \"{titles[title.Word]}\"", entry.Line));
                            else if (made.Foulborn is not null && edits.Uniques.Any(r => r.Foulborn is not null && r.Definition.Name == made.Definition.Name))
                                errors.Add(new("another unique of the same name already changes foulborn, which they share", entry.Line));
                            else edits.Uniques.Add(made);
                            if (edits.Uniques.Count == kept) readers.Slots?.Back(mark);
                        }
                        else readers.Slots?.Back(mark);
                    }
                }
            }
            catch (ForgeError e) { errors.Add(e); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add(new(e.Message, 0)); }
            edits.Mistakes.AddRange(errors.OrderBy(e => e.Line).Select(e => $"{name}, line {e.Line}: {e.Message}"));
        }
        return edits;
    }

    void WriteReference(string kind, Dictionary<string, string> files, int count, string? what = null)
    {
        string folder = Path.Combine(_folder, "reference", kind);
        Directory.CreateDirectory(folder);
        foreach (var (name, text) in files) WriteIfChanged(Path.Combine(folder, name), text);
        foreach (string old in Directory.EnumerateFiles(folder, "*.toml").Where(f => !files.ContainsKey(Path.GetFileName(f)))) File.Delete(old);
        _mod.Log($"Item Forge: {count} {what ?? kind} written to {folder}");
    }

    /// <summary>Puts the old versions of things this mod comes with beside the reference files.</summary>
    void CopyLegacy()
    {
        string from = Path.Combine(_mod.Folder, "reference", "legacy"), to = Path.Combine(_folder, "reference", "legacy");
        if (!Directory.Exists(from)) return;
        var files = Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(from, f), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, file) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(to, name))!);
            WriteIfChanged(Path.Combine(to, name), File.ReadAllText(file));
        }
        foreach (string old in Directory.EnumerateFiles(to, "*.toml", SearchOption.AllDirectories).Where(f => !files.ContainsKey(Path.GetRelativePath(to, f))).ToList()) File.Delete(old);
    }

    static void WriteIfChanged(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text) return;
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
