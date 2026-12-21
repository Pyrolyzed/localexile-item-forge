using System.Text.Encodings.Web;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace ItemForge;

/// <summary>
/// The server half of Item Forge. It writes every unique, gem and passive the server knows to data/mods/itemforge/reference/ and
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
    bool _writeGems;
    readonly ServerPassives _serverPassives = new();
    Passives? _passives;
    Masteries? _masteries;
    BaseStats? _baseStats;
    ServerBaseStats? _serverBaseStats;
    string _passiveTexts = "", _passivesApplied = "";
    bool _writePassives;
    /// <summary>The uniques whose reference files are still to be written: it takes seconds, so not while the server starts.</summary>
    Uniques? _toWrite;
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
        _serverBaseStats = new(mod.Manifest.Id);
        Check();
        _timer = new(_ => Check(), null, 2000, 2000);
    }

    public void Dispose()
    {
        _stopped = true;
        _timer?.Dispose();
        lock (_gate)
        {
            Clear();
            _client.Write(new Dictionary<string, Func<byte[], byte[]>>());
            if (_passivesApplied.Length > 0) _serverPassives.Apply(new Dictionary<string, Dictionary<int, Dictionary<string, object>>>());
            _serverBaseStats?.Dispose();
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

    /// <summary>Reads everything again when a file, a unique or a modifier changed since the last time.</summary>
    void Check()
    {
        if (_stopped || !_gate.TryEnter()) return;
        try
        {
            if (_stopped) return;
            string edits = string.Join('\n', EditFiles().Select(f => $"{f.FullName} {f.LastWriteTimeUtc.Ticks} {f.Length}"));
            // A mod that multiplies the masteries changes their tooltips.
            string files = edits + _client.Stamp() + _client.TextStamp([.. Gems.TextFiles, .. Passives.TextFiles]) + PassiveTree.MasteryStatsHookRevision;
            long uniques = UniquesRevision, mods = ModCatalog.OverlayRevision;
            bool game = uniques != _uniquesSeen || mods != _modsSeen;
            if (!game && files == _filesSeen)
            {
                _serverGems.Look();
                _serverPassives.Look();
                if (_toWrite is { } waiting)
                {
                    _toWrite = null;
                    WriteReference("uniques", waiting.Write(), waiting.Stock.Count);
                }
                else if (_writeGems)
                {
                    _writeGems = false;
                    WriteReference("gems", _gems!.Write(), _gems.Keys.Count);
                }
                else if (_writePassives)
                {
                    _writePassives = false;
                    WriteReference("passives", _passives!.Write(), _passives.Keys.Count);
                    WriteReference("masteries", _masteries!.Write(), _masteries.Keys.Count, "mastery choices");
                    WriteReference("player", _baseStats!.Write(), 1, "base stats");
                }
                return;
            }
            try { Apply(game); }
            finally
            {
                // Our own overlays and tables moved these too.
                (_filesSeen, _uniquesSeen, _modsSeen) = (edits + _client.Stamp() + _client.TextStamp([.. Gems.TextFiles, .. Passives.TextFiles])
                    + PassiveTree.MasteryStatsHookRevision, UniquesRevision, mods);
            }
        }
        catch (Exception e) { _mod.Log($"Item Forge: {e}"); }
        finally { _gate.Exit(); }
    }

    static long UniquesRevision => UniqueCatalog.OverlayRevision + GameDataCatalog.Revision;

    IEnumerable<FileInfo> EditFiles() => new DirectoryInfo(Edits).EnumerateFiles("*.toml", SearchOption.AllDirectories)
        .OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase);

    void Apply(bool gameChanged)
    {
        Clear();
        var items = Program.Items;
        var catalog = new UniqueCatalog(items);
        _text ??= new(StatDescriptions.Load());
        var uniques = new Uniques(items, catalog, [.. catalog.All], _text);
        if (gameChanged) _toWrite = uniques;
        _flavours = uniques.FlavourByArt;

        if (_client.TextStamp(Passives.TextFiles) is var words && words != _passiveTexts)
        {
            _passiveTexts = words;
            _passives = Passives.TextFiles.Any(f => _client.Text(f) is null) ? null : new(_client.Text);
            _masteries = _passives is null ? null : new(_client.Text);
            _baseStats = _passives is null ? null : new(_client.Text);
            _writePassives = _passives is not null;
        }
        if (_client.TextStamp(Gems.TextFiles) is var texts && texts != _gemTexts)
        {
            _gemTexts = texts;
            _gems = Gems.TextFiles.Any(f => _client.Text(f) is null) ? null : new(_client.Text);
            _writeGems = _gems is not null;
        }

        var (ready, gems, passives, mistakes) = ReadEdits(uniques, _gems, _passives, Edits, EditFiles(), _masteries, _baseStats, out var grants);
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
        WriteIfChanged(Path.Combine(_folder, "client.json"), JsonSerializer.Serialize(new { errors = mistakes }, Json));

        var changes = new Dictionary<string, Func<byte[], byte[]>>();
        if (titles.Count > 0) changes[TextTable.Words.Name] = _client.Texts(TextTable.Words, titles);
        if (flavour.Count > 0) changes[TextTable.Flavour.Name] = _client.Texts(TextTable.Flavour, flavour);
        var tables = Tables(gems);
        foreach (var table in DatTable.Gems)
            if (tables.TryGetValue(table.Name, out var rows)) changes[table.Name] = original => table.Replace(original, rows);
        var passiveTables = Tables(passives);
        if (passiveTables.TryGetValue(DatTable.Masteries.Name, out var choices))
        {
            var shown = _masteries!.Shown(choices);
            changes[DatTable.Masteries.Name] = original => DatTable.Masteries.Replace(original, shown);
        }
        _client.Write(changes);
        // Building the catalogs takes a second, so only when a gem changed.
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
        int choiceCount = passives.Count(p => p.Changes.Keys.Any(k => k.Table == DatTable.Masteries.Name));
        _mod.Log($"Item Forge: {ready.Count} unique(s), {gems.Count} gem(s), {passives.Count - choiceCount} passive(s), {choiceCount} mastery choice(s) "
            + $"and {grants.Count} part(s) of [player] changed, {mistakes.Count} mistake(s)");
        foreach (string mistake in mistakes) _mod.Log($"Item Forge: {mistake}");
        foreach (string warning in gems.SelectMany(g => g.Warnings)) _mod.Log($"Item Forge: warning: {warning}");
    }

    /// <summary>Leaves the changed passives for the client half: by the passive's id, the new value of each changed column.</summary>
    void TellClient(Dictionary<int, Dictionary<string, object>> nodes)
    {
        string path = Path.Combine(_folder, "client", "passives.json");
        if (nodes.Count == 0) { if (File.Exists(path)) File.Delete(path); return; }
        var table = ClientTables.Table(DatTable.Passives.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteIfChanged(path, JsonSerializer.Serialize(nodes.OrderBy(n => n.Key).ToDictionary(n => table[n.Key].Text("Id")!, n => n.Value), Json));
    }

    /// <summary>The changed cells of every gem or passive, by table and row.</summary>
    public static Dictionary<string, Dictionary<int, Dictionary<string, object>>> Tables(IEnumerable<ForgedRows> gems) =>
        gems.SelectMany(g => g.Changes).GroupBy(c => c.Key.Table).ToDictionary(t => t.Key, t => t.GroupBy(c => c.Key.Row)
            .ToDictionary(r => r.Key, r => r.SelectMany(c => c.Value).DistinctBy(c => c.Key).ToDictionary(c => c.Key, c => c.Value)));

    /// <summary>Every edited unique, gem and passive without a mistake, and every mistake as "file, line n: what".</summary>
    /// <param name="gems">null before the client half has kept the game's description files, as <paramref name="passives"/>,
    /// <paramref name="masteries"/> and <paramref name="baseStats"/>.</param>
    /// <param name="grants">The base stats of [player].</param>
    public static (List<ForgedUnique> Ready, List<ForgedRows> Gems, List<ForgedRows> Passives, List<string> Mistakes) ReadEdits(Uniques uniques, Gems? gems,
        Passives? passives, string folder, IEnumerable<FileInfo> files, Masteries? masteries, BaseStats? baseStats, out List<BaseStats.Grant> grants)
    {
        grants = [];
        var ready = new List<ForgedUnique>();
        var readyGems = new List<ForgedRows>();
        var readyPassives = new List<ForgedRows>();
        var cells = new Dictionary<(string, int, string), (string Of, string Value)>();
        var mistakes = new List<string>();
        var from = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var titles = new Dictionary<uint, string>();
        foreach (var file in files)
        {
            string name = Path.GetRelativePath(folder, file.FullName);
            var errors = new List<ForgeError>();
            try
            {
                foreach (var (section, value) in TomlReader.Parse(File.ReadAllText(file.FullName)).Items)
                {
                    string kind = section.ToLowerInvariant();
                    if (kind is not ("uniques" or "gems" or "passives" or "masteries" or "player") || value.Value is not TomlTable table)
                    {
                        errors.Add(new($"\"{section}\" is not known here: a unique starts with [uniques.its_name], a gem with [gems.its_name], a passive with [passives.its_name], "
                            + "a mastery's choice with [masteries.its_id], the characters' own stats with [player]", value.Line));
                        continue;
                    }
                    if ((kind == "gems" && gems is null) || (kind == "passives" && passives is null) || (kind == "masteries" && masteries is null) || (kind == "player" && baseStats is null))
                    {
                        errors.Add(new($"{kind} can be changed once the game has started with this version of Item Forge; it counts from the next start on", value.Line));
                        continue;
                    }
                    if (kind == "player")
                    {
                        // Each part once, as an item: [player] or [player.marauder] in two files is a mistake in the second.
                        var parts = baseStats!.Read(table, value.Line, errors);
                        foreach (var part in parts)
                            if (!from.TryAdd(part.Key, name)) errors.Add(new($"[{part.Key}] is also in {from[part.Key]}, which is used", value.Line));
                            else grants.Add(part);
                        continue;
                    }
                    foreach (var (key, entry) in table.Items)
                    {
                        string full = kind == "uniques" ? key : $"{kind}.{key}";
                        if (kind == "masteries")
                        {
                            if (entry.Value is not TomlTable choice) errors.Add(new($"a mastery's choice is written [masteries.{key}]", entry.Line));
                            else if (!from.TryAdd(full, name)) errors.Add(new($"{key} is also changed in {from[full]}, which is used", entry.Line));
                            else if (masteries!.Read(key, choice, entry.Line, errors) is { } changed) readyPassives.Add(changed);
                            continue;
                        }
                        if (entry.Value is not TomlTable fields) errors.Add(new($"a {kind[..^1]} is written [{section}.{key}]", entry.Line));
                        else if (!from.TryAdd(full, name)) errors.Add(new($"{key} is also changed in {from[full]}, which is used", entry.Line));
                        else if (kind != "uniques")
                        {
                            if ((kind == "gems" ? gems!.Read(key, fields, entry.Line, errors) : passives!.Read(key, fields, entry.Line, errors)) is not { } changed) continue;
                            // A few gems share a table's row: a Vaal gem and its other versions, the Gemling's copies. A passive has two names.
                            var mine = changed.Changes.SelectMany(c => c.Value.Select(v => (Cell: (c.Key.Table, c.Key.Row, v.Key), Value: JsonSerializer.Serialize(v.Value)))).ToList();
                            if (mine.FirstOrDefault(m => cells.TryGetValue(m.Cell, out var other) && other.Value != m.Value) is { Value: not null } clash)
                                errors.Add(new($"{key} shares its {clash.Cell.Key} with {cells[clash.Cell].Of}, which is changed differently", entry.Line));
                            else
                            {
                                foreach (var (cell, text) in mine) cells.TryAdd(cell, (key, text));
                                (kind == "gems" ? readyGems : readyPassives).Add(changed);
                            }
                        }
                        else if (uniques.Read(key.ToLowerInvariant(), fields, entry.Line, errors) is { } made)
                        {
                            // Uniques of one name share its text in the client.
                            if (made.Title is { } title && !titles.TryAdd(title.Word, title.Text) && titles[title.Word] != title.Text)
                                errors.Add(new($"another unique of the same name already has the title \"{titles[title.Word]}\"", entry.Line));
                            else if (made.Foulborn is not null && ready.Any(r => r.Foulborn is not null && r.Definition.Name == made.Definition.Name))
                                errors.Add(new("another unique of the same name already changes foulborn, which they share", entry.Line));
                            else ready.Add(made);
                        }
                    }
                }
            }
            catch (ForgeError e) { errors.Add(e); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add(new(e.Message, 0)); }
            mistakes.AddRange(errors.OrderBy(e => e.Line).Select(e => $"{name}, line {e.Line}: {e.Message}"));
        }
        return (ready, readyGems, readyPassives, mistakes);
    }

    void WriteReference(string kind, Dictionary<string, string> files, int count, string? what = null)
    {
        string folder = Path.Combine(_folder, "reference", kind);
        Directory.CreateDirectory(folder);
        foreach (var (name, text) in files) WriteIfChanged(Path.Combine(folder, name), text);
        foreach (string old in Directory.EnumerateFiles(folder, "*.toml").Where(f => !files.ContainsKey(Path.GetFileName(f)))) File.Delete(old);
        _mod.Log($"Item Forge: {count} {what ?? kind} written to {folder}");
    }

    static void WriteIfChanged(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text) return;
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
