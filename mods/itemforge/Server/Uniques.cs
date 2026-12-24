using System.Globalization;
using System.Text;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace ItemForge;

/// <summary>An edited unique, ready to register.</summary>
public sealed record ForgedUnique(string Key, UniqueCatalog.Definition Definition, int? LevelRequirement, string? BaseTypeId,
    (ushort Hash, string Text)? Flavour, (uint Word, string Text)? Title)
{
    /// <summary>The modifiers its Foulborn version can swap (original, Foulborn), or null when they stay as they are.</summary>
    public IReadOnlyList<(string Original, string Foulborn)>? Foulborn { get; init; }

    /// <summary>How many of this jewel can be on the passive tree, or null when that stays as it is.</summary>
    public int? Limit { get; init; }

    /// <summary>The modifiers the entry gives by their words: these stay what they say, whatever else changes the modifier.</summary>
    public IReadOnlySet<string> ByWords { get; init; } = new HashSet<string>();
}

/// <summary>Writes uniques as TOML and turns edited TOML back into definitions the server creates items from.</summary>
public sealed class Uniques
{
    static readonly string[] Fields = ["title", "base", "item_level", "level_requirement", "influence", "tags", "enchants", "implicits",
        "sockets", "linked", "white_sockets", "mods", "random", "foulborn", "flavor_text", "item_art", "limit", "radius"];

    /// <summary>The named radii of jewels, as the client has them (PassiveJewelRadii).</summary>
    static readonly (string Name, int Size)[] Radii = [("small", 800), ("medium", 1200), ("large", 1500), ("very large", 2000), ("massive", 2400)];

    static string RadiusNote => "#\n# Every radius a jewel can have, as distance on the passive tree (Massive is the farthest the game goes):\n"
        + string.Concat(Radii.Select(r => $"#   {$"\"{r.Name}\"",-12} = {r.Size}\n"))
        + "# Jewels with a radius line can have any of these. Thread of Hope's rings, Timeless Jewels and Impossible Escape can't\n"
        + "# change. Jewel Radius in Pyro's Tweaks gives small, medium and large other sizes for every jewel.\n";

    const string RadiusStat = "local_jewel_effect_base_radius", RingStat = "local_jewel_variable_ring_radius_value", SurvivalStat = "local_is_survival_jewel";
    /// <summary>The game's modifier with a radius and nothing else, for the jewels that get theirs from the server's code.</summary>
    const string RadiusMod = "JewelEffectBaseRadiusUnique__1";

    /// <summary>Uniques whose modifiers the server makes in code, so a list here would not be used.</summary>
    static readonly HashSet<string> MadeInCode = new(StringComparer.Ordinal) { "Impossible Escape", "That Which Was Taken" };

    readonly ItemCatalog _items;
    // As the game has them: what this mod changes about modifiers and base items comes after, and doesn't show in the reference.
    readonly Dictionary<string, ModCatalog.Mod> _mods = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string[]> _implicits = new(StringComparer.OrdinalIgnoreCase);
    readonly ModText _text;
    readonly Slots _slots;
    /// <summary>The entry being read, and what to say about it.</summary>
    string _reading = "";
    readonly List<string> _warnings = [];
    readonly UniqueCatalog _catalog;
    readonly Dictionary<string, List<ModCatalog.Mod>> _byStat = new(StringComparer.Ordinal);
    readonly Dictionary<string, (string Id, ushort Hash)> _artById = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (string Id, ushort Hash)> _artByFile = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<ushort, (string Id, string File)> _art = [];
    readonly Dictionary<string, (ushort Hash, string Text)> _flavour = new(StringComparer.Ordinal);

    /// <summary>The names the client has a text for, by the key an item carries.</summary>
    readonly HashSet<uint> _words = [];

    /// <summary>The flavour text's key for each art that has one.</summary>
    public IReadOnlyDictionary<ushort, ushort> FlavourByArt { get; }

    /// <summary>The game's uniques (other mods' included) by their key in the files.</summary>
    public IReadOnlyDictionary<string, UniqueCatalog.Definition> Stock { get; }

    /// <param name="stock">Every unique without this mod's own changes.</param>
    public Uniques(ItemCatalog items, UniqueCatalog catalog, IReadOnlyList<UniqueCatalog.Definition> stock, ModText text, Slots slots)
    {
        (_items, _catalog, _text, _slots) = (items, catalog, text, slots);
        foreach (var mod in items.Mods.All.Where(m => !Slots.IsSlot(m.Id))) _mods.TryAdd(mod.Id, mod);
        foreach (var definition in stock)
            if (items.Find(definition.BaseTypeId)?.Implicits is { } own) _implicits[definition.BaseTypeId] = [.. own.Select(m => m.Id)];
        foreach (var mod in _mods.Values)
            foreach (string stat in mod.Stats.Select(s => s.Name).Distinct(StringComparer.Ordinal))
            {
                if (!_byStat.TryGetValue(stat, out var list)) _byStat[stat] = list = [];
                list.Add(mod);
            }
        foreach (var row in ClientTables.TableOrEmpty("ItemVisualIdentity"))
        {
            string id = row.Text("Id") ?? "", file = ArtPath(row.Text("DDSFile") ?? "");
            ushort hash = (ushort)row.Int("HASH16");
            if (hash == 0 || id.Length == 0) continue;
            _art.TryAdd(hash, (id, file));
            _artById.TryAdd(id, (id, hash));
            if (file.Length > 0) _artByFile.TryAdd(file, (id, hash));
        }
        foreach (var row in ClientTables.TableOrEmpty("FlavourText"))
            if (row.Text("Id") is { Length: > 0 } id && row.Text("Text") is { Length: > 0 } words)
                _flavour.TryAdd(id, ((ushort)row.Int("__col1"), words.Replace("\r", "")));
        // A few of the ids have a trailing underscore in one of the two tables only.
        foreach (var (id, own) in _flavour.ToList()) _flavour.TryAdd(id.TrimEnd('_'), own);
        FlavourByArt = _art.Where(a => _flavour.ContainsKey(a.Value.Id.TrimEnd('_'))).ToDictionary(a => a.Key, a => FlavourOf(a.Value.Id)!.Value.Hash);
        foreach (var row in ClientTables.TableOrEmpty("Words"))
            if (row.UIntOrNull("HASH32") is { } word) _words.Add(word);

        var keys = new Dictionary<string, UniqueCatalog.Definition>(StringComparer.Ordinal);
        // The first of a name has the plain key, so a mod that adds another one with it later does not rename the game's.
        foreach (var definition in stock)
        {
            string key = Snake(definition.Name);
            if (keys.ContainsKey(key)) key += "_" + Snake(items.Find(definition.BaseTypeId)?.Name ?? definition.BaseTypeId);
            string unused = key;
            for (int n = 2; keys.ContainsKey(unused); n++) unused = key + "_" + n;
            keys[unused] = definition;
        }
        Stock = keys;
    }

    /// <summary>The ids of the modifiers a unique can have, its implicits aside.</summary>
    public static IEnumerable<string> ModifiersOf(UniqueCatalog.Definition definition) => definition.Mods
        .Concat(definition.Variants?.SelectMany(v => v.Mods) ?? []).Concat(definition.RollGroups?.SelectMany(g => g.Options) ?? []);

    /// <summary>Every modifier of a unique with the unique's name.</summary>
    public IEnumerable<(string Mod, string On)> ModifiersOn() =>
        Stock.Values.SelectMany(d => ModifiersOf(d).Concat(d.Implicits ?? []).Select(m => (m, d.Name)));

    /// <summary>What may not work as hoped, for the log.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>A modifier's row in the game's table.</summary>
    public int? RowOf(string mod) => _mods.GetValueOrDefault(mod)?.Row;

    /// <summary>"Kaom's Heart" as kaoms_heart.</summary>
    public static string Snake(string name)
    {
        var key = new StringBuilder();
        foreach (char c in name.Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c)) key.Append(char.ToLowerInvariant(c));
            else if (c is '\'' or '’' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            else if (key.Length > 0 && key[^1] != '_') key.Append('_');
        }
        return key.ToString().TrimEnd('_');
    }

    (ushort Hash, string Text)? FlavourOf(string art) =>
        _flavour.TryGetValue(art, out var own) || _flavour.TryGetValue(art.TrimEnd('_'), out own) ? own : null;

    static string ArtPath(string file) =>
        (file.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file).Replace('\\', '/');

    bool ModsMadeInCode(UniqueCatalog.Definition definition) =>
        MadeInCode.Contains(definition.Name) || definition.BaseTypeId == TimelessJewelCatalog.BaseId;

    static int RadiusAt(ModCatalog.Mod mod) => mod.Stats.ToList().FindIndex(s => s.Name == RadiusStat);

    bool HasStat(Item item, string stat) => item.Mods.Any(m => _items.Mods.ByHash(m.Hash)?.Stats.Any(s => s.Name == stat) == true);

    /// <summary>A jewel's radius, or null when it has none: a ring as Thread of Hope's is something else.</summary>
    int? RadiusOf(Item item)
    {
        if (HasStat(item, RingStat)) return null;
        foreach (var mod in item.Mods)
            if (_items.Mods.ByHash(mod.Hash) is { } row && RadiusAt(row) is >= 0 and var at && at < mod.Values.Count && mod.Values[at] > 0) return mod.Values[at];
        return null;
    }

    /// <summary>Why a unique can't have a limit of its own, or null.</summary>
    string? NoLimit(UniqueCatalog.Definition definition, ItemCatalog.BaseType type, Item made) =>
        type.Class != "Jewel" ? "is only for jewels that go into the passive tree's own sockets"
        : definition.BaseTypeId == TimelessJewelCatalog.BaseId ? "can't be set for a Timeless Jewel: they count together, by LocalExile's system setting timeless_jewel_limit"
        : HasStat(made, SurvivalStat) ? "can't be set for a Survival jewel: they count together" : null;

    // ---- Writing ----

    readonly Dictionary<UniqueCatalog.Definition, (ItemCatalog.BaseType? Type, Item? Made, int Level)> _asInGame = [];

    /// <summary>Notes what <see cref="Write()"/> needs of the live catalogs, while nothing in them is changed.</summary>
    public void Remember()
    {
        foreach (var definition in Stock.Values) _asInGame[definition] = Live(definition);
    }

    (ItemCatalog.BaseType? Type, Item? Made, int Level) Live(UniqueCatalog.Definition definition)
    {
        var type = _items.Find(definition.BaseTypeId);
        var made = Make(definition);
        return (type, made, made is null || type is null ? 0 : ItemModStats.LevelRequirement(made, type.DropLevel, _items.Mods));
    }

    /// <summary>The unique without the ranges of its own that <paramref name="changed"/> gives its modifiers other ones for, or
    /// null when it has none: those would hide the changed ones.</summary>
    /// <param name="stock">The game's one: ranges that differ from its were asked for and stay.</param>
    public UniqueCatalog.Definition? WithoutRanges(UniqueCatalog.Definition definition, UniqueCatalog.Definition stock, IReadOnlyDictionary<int, Dictionary<string, object>> changed,
        IReadOnlyDictionary<int, Slots.Use> replaced, IReadOnlySet<string>? byWords = null)
    {
        if (definition.Ranges is not { Length: > 0 } ranges) return null;
        var left = ranges.Where(r => !(stock.Ranges?.Contains(r) == true && RowOf(r.Mod) is { } row
            && (replaced.ContainsKey(row) ? byWords?.Contains(r.Mod) != true : (changed.TryGetValue(row, out var cells) && cells.ContainsKey($"Stat{r.Stat + 1}Min"))))).ToArray();
        return left.Length == ranges.Length ? null : definition with { Ranges = left };
    }

    /// <summary>The unique with the changed modifiers where [modifiers] gives some other stats: those have ids of their own. What its entry
    /// says in words still is what it says. Items there are have the game's ones, so what the unique says of those stays too.</summary>
    /// <param name="stock">The game's one.</param>
    public ForgedUnique Following(ForgedUnique made, UniqueCatalog.Definition? stock, IReadOnlyDictionary<int, Slots.Use> replaced)
    {
        string Now(string mod) => !made.ByWords.Contains(mod) && RowOf(mod) is { } row && replaced.TryGetValue(row, out var use) ? use.Id : mod;
        var d = made.Definition;
        RollRanges(out var ranges);
        if (ranges is null && !ModifiersOf(d).Concat(d.Implicits ?? []).Concat(made.Foulborn?.SelectMany(p => new[] { p.Original, p.Foulborn }) ?? []).Any(m => Now(m) != m)) return made;
        return made with
        {
            Definition = d with
            {
                Mods = [.. d.Mods.Select(Now)], Implicits = d.Implicits is { } implicits ? [.. implicits.Select(Now)] : null,
                Variants = d.Variants is { } variants ? [.. variants.Select(v => v with { Mods = [.. v.Mods.Select(Now)] })] : null,
                RollGroups = d.RollGroups is { } groups ? [.. groups.Select(g => g with { Options = [.. g.Options.Select(Now)] })] : null,
                Ranges = ranges ?? d.Ranges,
            },
            Foulborn = made.Foulborn is { } pairs ? [.. pairs.SelectMany(p => new[] { (p.Original, Now(p.Foulborn)), (Now(OnUnique(d, p.Original)), Now(p.Foulborn)) }
                .Take(Now(OnUnique(d, p.Original)) == OnUnique(d, p.Original) ? 1 : 2))] : null,
        };

        void RollRanges(out UniqueCatalog.RollRange[]? now)
        {
            now = null;
            var own = (d.Ranges ?? []).Select(r => r with { Mod = Now(r.Mod) }).ToList();
            var old = (stock?.Ranges ?? []).Where(r => RowOf(r.Mod) is { } row && replaced.ContainsKey(row) && !own.Any(o => o.Mod == r.Mod && o.Stat == r.Stat && o.Implicit == r.Implicit)).ToList();
            if (old.Count > 0 || !own.SequenceEqual(d.Ranges ?? [])) now = [.. own, .. old];
        }
    }

    /// <summary>The modifier of the unique that a Foulborn pair's original stands for: as the server does, one that isn't on it is the one with
    /// the same stats.</summary>
    string OnUnique(UniqueCatalog.Definition definition, string original)
    {
        var ids = ModifiersOf(definition).ToList();
        return ids.Contains(original, StringComparer.OrdinalIgnoreCase) || !_mods.TryGetValue(original, out var mod) ? original
            : ids.FirstOrDefault(id => _mods.TryGetValue(id, out var other) && SameStats(other, mod)) ?? original;
    }

    /// <summary>One of the game's uniques with the changed modifiers, or null when it has none.</summary>
    public ForgedUnique? Following(string key, UniqueCatalog.Definition stock, IReadOnlyDictionary<int, Dictionary<string, object>> changed, IReadOnlyDictionary<int, Slots.Use> replaced)
    {
        var made = new ForgedUnique(key, WithoutRanges(stock, stock, changed, replaced) ?? stock, null, null, null, null) { Foulborn = FoulbornWith(stock, replaced) };
        var now = Following(made, stock, replaced);
        return ReferenceEquals(now, made) && ReferenceEquals(made.Definition, stock) ? null : now;
    }

    /// <summary>The game's Foulborn pairs of a unique when one of their modifiers has other stats, or null.</summary>
    public IReadOnlyList<(string Original, string Foulborn)>? FoulbornWith(UniqueCatalog.Definition definition, IReadOnlyDictionary<int, Slots.Use> replaced) =>
        StockFoulborn(definition) is var pairs && pairs.Any(p => new[] { OnUnique(definition, p.Original), p.Foulborn }.Any(m => RowOf(m) is { } row && replaced.ContainsKey(row))) ? pairs : null;

    /// <summary>The reference files: name (by item class) and text.</summary>
    public Dictionary<string, string> Write()
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Stock.GroupBy(s => Snake(_items.Find(s.Value.BaseTypeId)?.Class ?? "other"))
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var text = new StringBuilder("# Written by Item Forge: changes here are lost. To change a unique, copy its [header] and the\n"
                + "# lines to change into a .toml file in the edits folder. Lines left out stay as the game has them.\n");
            var entries = group.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => Write(s.Key, s.Value)).ToList();
            if (entries.Any(e => e.Contains("\nradius = ", StringComparison.Ordinal))) text.Append(RadiusNote);
            foreach (string entry in entries) text.Append('\n').Append(entry);
            files[(group.Key.Length == 0 ? "other" : group.Key) + ".toml"] = text.ToString();
        }
        return files;
    }

    public string Write(string key, UniqueCatalog.Definition definition)
    {
        var text = new StringBuilder($"[uniques.{key}]\n");
        var (type, made, level) = _asInGame.TryGetValue(definition, out var noted) ? noted : Live(definition);
        if (type is null || made is null) text.Append("# The server can't make this one, so it can't be edited.\n");
        text.Append($"title = {TomlReader.Quote(definition.CustomName ?? definition.Name)}\n");
        text.Append($"base = {TomlReader.Quote(type is null ? definition.BaseTypeId : BaseName(type))}\n");
        text.Append($"item_level = {definition.ItemLevel}\n");
        if (made is not null && type is not null && definition.Variants is null && definition.RollGroups is null)
            text.Append($"level_requirement = {level}\n");
        if (definition.Influences != ItemInfluence.None)
            text.Append($"influence = [{string.Join(", ", definition.Influences.ToString().Split(", ").Select(i => $"\"{i}\""))}]\n");
        var tags = new List<string>();
        if (definition.Corrupted) tags.Add("\"corrupted\"");
        if (definition.Mirrored) tags.Add("\"mirrored\"");
        if (tags.Count > 0) text.Append($"tags = [{string.Join(", ", tags)}]\n");

        if (type is not null && made is not null && definition.JewelLimit > 0 && NoLimit(definition, type, made) is null) text.Append($"limit = {definition.JewelLimit}\n");
        if (made is not null && RadiusOf(made) is { } radius && Radii.FirstOrDefault(r => r.Size == radius).Name is { } size) text.Append($"radius = \"{size}\"\n");

        string[] implicits = definition.Implicits ?? [.. type?.Implicits?.Select(m => m.Id) ?? []];
        if (implicits.Length > 0) List("implicits", implicits, true);
        if (ModsMadeInCode(definition)) text.Append("# Its modifiers are made by the game's code and can't be listed here.\n");
        else List("mods", definition.Mods, false);
        WriteFoulborn();
        foreach (var variant in definition.Variants ?? []) text.Append($"# Variant \"{variant.Name}\" keeps its own modifiers.\n");
        if (made is not null && _art.TryGetValue(made.VisualIdentity, out var art))
        {
            if (FlavourOf(art.Id) is { } flavour) text.Append($"flavor_text = {TomlReader.Quote(flavour.Text)}\n");
            text.Append($"item_art = {TomlReader.Quote(_artByFile.TryGetValue(art.File, out var same) && same.Id == art.Id ? art.File : art.Id)}\n");
        }
        foreach (var pool in definition.RollGroups ?? [])
        {
            text.Append($"\n[[uniques.{key}.random]]\ncount = {pool.Count}\n");
            if (pool.HighLevel is { } high) text.Append($"high_level = {high}\nhigh_level_count = {pool.HighLevelCount ?? pool.Count}\n");
            if (pool.Section != ModSection.Explicit) text.Append($"section = \"{pool.Section.ToString().ToLowerInvariant()}\"\n");
            // Only how the weights compare matters: 1000 each is no weight at all.
            int shared = pool.Weights?.Aggregate(0, (x, y) => (int)System.Numerics.BigInteger.GreatestCommonDivisor(x, y)) ?? 1;
            List("modifiers", pool.Options, pool.Section == ModSection.Implicit, shared > 1 ? [.. pool.Weights!.Select(w => w / shared)] : pool.Weights);
        }
        return text.ToString();

        void WriteFoulborn()
        {
            if (StockFoulborn(definition) is not { Count: > 0 } pairs) return;
            var originals = Originals(definition, pairs);
            var swaps = pairs.Select(p => _mods.GetValueOrDefault(p.Foulborn)).OfType<ModCatalog.Mod>().Distinct().ToList();
            text.Append("foulborn = [\n");
            foreach (var (original, foulborn) in pairs)
            {
                if (_mods.GetValueOrDefault(original) is not { } from || _mods.GetValueOrDefault(foulborn) is not { } to) continue;
                string words = string.Join("\n", _text.Word(originals[from])), swap = string.Join("\n", _text.Word(Ranges(to, null, false)));
                bool unclear = originals.Any(o => o.Key != from && ModText.Same(Worded(o.Value), ModText.Read(words)));
                bool unclearSwap = swaps.Any(o => o != to && ModText.Same(Worded(Ranges(o, null, false)), ModText.Read(swap)));
                text.Append($"\t{{ replaces = {One(words, original, unclear)}, with = {One(swap, foulborn, unclearSwap)} }},\n");
            }
            text.Append("]\n");
        }

        static string One(string words, string id, bool unclear) => words.Length == 0 ? $"{{ id = {TomlReader.Quote(id)} }}"
            : unclear ? $"{{ mod = {TomlReader.Quote(words)}, id = {TomlReader.Quote(id)} }}" : TomlReader.Quote(words);

        void List(string name, string[] ids, bool isImplicit, int[]? weights = null)
        {
            if (ids.Length == 0) { text.Append(name).Append(" = []\n"); return; }
            text.Append(name).Append(" = [\n");
            for (int i = 0; i < ids.Length; i++) text.Append('\t').Append(Write(definition, type, ids, i, isImplicit, weights)).Append(",\n");
            text.Append("]\n");
        }
    }

    Item? Make(UniqueCatalog.Definition definition)
    {
        // The catalog looks its modifiers up, so those of Item Forge's own have to be there.
        _slots.Register();
        return _catalog.Create(definition, new Random(1));
    }

    string BaseName(ItemCatalog.BaseType type) =>
        _items.All.FirstOrDefault(t => t.Supported && t.Name.Equals(type.Name, StringComparison.OrdinalIgnoreCase))?.Id == type.Id ? type.Name : type.Id;

    /// <summary>A modifier as its words, with its id too when the words alone would be read as another one.</summary>
    string Write(UniqueCatalog.Definition definition, ItemCatalog.BaseType? type, string[] ids, int at, bool isImplicit, int[]? weights)
    {
        string id = ids[at];
        bool fractured = ReferenceEquals(ids, definition.Mods) && at < definition.Fractured;
        int weight = weights is not null && at < weights.Length ? weights[at] : 1;
        string Words(string mod) => _mods.GetValueOrDefault(mod) is { } row ? string.Join("\n", _text.Word(Ranges(row, definition, isImplicit))) : "";
        string words = Words(id);
        bool alone = words.Length > 0 && !fractured && type is not null;
        if (alone)
        {
            var read = ModText.Read(words);
            alone = ids.Where((_, i) => i != at).All(other => !ModText.Same(ModText.Read(Words(other)), read));
        }
        if (alone && weight == 1) return TomlReader.Quote(words);
        var parts = new List<string>();
        if (words.Length > 0) parts.Add("mod = " + TomlReader.Quote(words));
        if (!alone) parts.Add("id = " + TomlReader.Quote(id));
        if (weight != 1) parts.Add($"weight = {weight}");
        if (fractured) parts.Add("fractured = true");
        return "{ " + string.Join(", ", parts) + " }";
    }

    /// <summary>The game's Foulborn pairs of a unique, without this mod's own.</summary>
    static IReadOnlyList<(string Original, string Foulborn)> StockFoulborn(UniqueCatalog.Definition definition) =>
        GameDataCatalog.FoulbornMods.GetValueOrDefault(UniqueCatalog.NameKey(definition.Name)) ?? [];

    /// <summary>The modifiers the pairs replace, with the numbers they have on the unique. As the server does, one that
    /// isn't on it stands for the one with the same stats.</summary>
    Dictionary<ModCatalog.Mod, List<StatRange>> Originals(UniqueCatalog.Definition definition, IEnumerable<(string Original, string Foulborn)> pairs)
    {
        var listed = definition.Mods.Select(id => _mods.GetValueOrDefault(id)).OfType<ModCatalog.Mod>().ToList();
        return pairs.Select(p => _mods.GetValueOrDefault(p.Original)).OfType<ModCatalog.Mod>().Distinct().ToDictionary(m => m, m =>
            Ranges(listed.Contains(m) ? m : listed.FirstOrDefault(l => SameStats(l, m)) ?? m, definition, false));
    }

    static bool SameStats(ModCatalog.Mod a, ModCatalog.Mod b) => a.Stats.Count > 0 && a.Stats.Select(s => s.Name).SequenceEqual(b.Stats.Select(s => s.Name));

    internal static List<StatRange> Ranges(ModCatalog.Mod mod, UniqueCatalog.Definition? definition, bool isImplicit) =>
        [.. mod.Stats.Select((s, i) =>
        {
            var (min, max) = !mod.RangeOverridden(i) && definition?.Ranges?.FirstOrDefault(r => r.Mod == mod.Id && r.Stat == i
                && r.Implicit == isImplicit) is { } own ? (Math.Min(own.Min, own.Max), Math.Max(own.Min, own.Max)) : mod.RangeAt(i);
            return new StatRange(s.Name, min, max);
        })];

    ModText.Line Worded(IReadOnlyList<StatRange> ranges) => _text.Worded(ranges);

    // ---- Reading ----

    internal sealed record Wanted(string? Words, string? Id, bool Hidden, bool Fractured, int Line, int Weight = 1);
    sealed record Chosen(ModCatalog.Mod Mod, List<StatRange> Ranges, Wanted From);

    /// <summary>The unique an entry describes: the stock one with what the entry says changed. Every mistake goes to
    /// <paramref name="errors"/>; null when there is one.</summary>
    public ForgedUnique? Read(string key, TomlTable entry, int line, List<ForgeError> errors)
    {
        if (!Stock.TryGetValue(key, out var stock))
        {
            errors.Add(new($"there is no unique \"{key}\"{Near(key, Stock.Keys)}", line));
            return null;
        }
        int before = errors.Count;
        _reading = key;
        foreach (var (name, value) in entry.Items)
            if (!Fields.Contains(name, StringComparer.OrdinalIgnoreCase)) errors.Add(new($"\"{name}\" {Unknown(name)}", value.Line));
        if (_items.Find(stock.BaseTypeId) is not { } stockType || Make(stock) is not { } stockItem)
        {
            errors.Add(new("the server can't make this unique, so it can't be edited", line));
            return null;
        }
        var type = stockType;
        var definition = stock;
        int? level = null;
        string? movedTo = null;
        (ushort, string)? flavour = null;
        (uint, string)? newTitle = null;

        // Each field by itself, so one start shows every mistake.
        void Field(string name, Action<TomlValue> read)
        {
            if (!entry.Items.TryGetValue(name, out var value)) return;
            try { read(value); } catch (ForgeError e) { errors.Add(e); }
        }

        Field("title", v =>
        {
            string title = Text(v, "title").Trim();
            if (title.Length == 0) throw new ForgeError("title is empty", v.Line);
            if (title == (stock.CustomName ?? stock.Name).Trim()) return;
            // The client shows no name at all for a unique that carries one of its own, only the text of its name's key.
            // A mod that gives its unique a key of its own brings the text to the client itself.
            if (_catalog.NameWord(stock) is not { } word || (stock.NameWordHash is null && !_words.Contains(word)))
                throw new ForgeError("the client has no name of this unique to change", v.Line);
            newTitle = (word, title);
            definition = definition with { CustomName = null };
        });
        Field("base", v =>
        {
            string name = Text(v, "base");
            if (stockType.Id == name || stockType.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return;
            var found = _items.All.FirstOrDefault(t => t.Id == name)
                ?? _items.All.FirstOrDefault(t => t.Supported && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw new ForgeError($"there is no base type \"{name}\"{Near(name, _items.All.Select(t => t.Name))}", v.Line);
            if (!found.Supported) throw new ForgeError($"the server can't make items of the base \"{name}\"", v.Line);
            if (stock.Variants is not null) throw new ForgeError("this unique has variants with their own bases, so its base can't change", v.Line);
            (type, movedTo) = (found, found.Id);
        });
        Field("item_level", v => definition = definition with { ItemLevel = (byte)Whole(v, "item_level", 1, 100) });
        Field("level_requirement", v => level = Whole(v, "level_requirement", 0, 100));
        Field("influence", v =>
        {
            var all = ItemInfluence.None;
            foreach (var (name, at) in Words(v, "influence"))
                all |= Enum.GetNames<ItemInfluence>().FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } found
                    ? Enum.Parse<ItemInfluence>(found)
                    : throw new ForgeError($"there is no influence \"{name}\" (Shaper, Elder, Crusader, Redeemer, Hunter, Warlord)", at);
            definition = definition with { Influences = all };
        });
        Field("tags", v =>
        {
            bool corrupted = false, mirrored = false;
            foreach (var (name, at) in Words(v, "tags"))
                switch (name.ToLowerInvariant())
                {
                    case "corrupted": corrupted = true; break;
                    case "mirrored": mirrored = true; break;
                    case "foulborn": throw new ForgeError("foulborn is not a tag here: foulborn = [ ] lists the modifiers a Foulborn version swaps", at);
                    case "fractured": throw new ForgeError("mark the modifier instead: { mod = \"...\", fractured = true }", at);
                    case "split" or "synthesised" or "synthesized": throw new ForgeError($"the tag \"{name}\" is not supported yet", at);
                    default: throw new ForgeError($"there is no tag \"{name}\" (corrupted, mirrored)", at);
                }
            definition = definition with { Corrupted = corrupted, Mirrored = mirrored };
        });

        int? limit = null, radius = null;
        int radiusLine = line;
        bool sameRadius = false;
        Field("limit", v =>
        {
            if (NoLimit(stock, stockType, stockItem) is { } why) throw new ForgeError($"limit {why}", v.Line);
            int wanted = Whole(v, "limit", 1, 100);
            if (wanted == stock.JewelLimit) return;
            limit = wanted;
            definition = definition with { JewelLimit = wanted };
        });
        Field("radius", v =>
        {
            string name = Text(v, "radius").Trim();
            int size = Radii.FirstOrDefault(r => r.Name.Equals(name.Replace('_', ' '), StringComparison.OrdinalIgnoreCase)).Size;
            if (size == 0) throw new ForgeError($"there is no radius \"{name}\" ({string.Join(", ", Radii.Select(r => r.Name))})", v.Line);
            if (HasStat(stockItem, RingStat)) throw new ForgeError("this jewel has a ring, not a radius, so it can't change", v.Line);
            if (RadiusOf(stockItem) is not { } own) throw new ForgeError("this unique has no radius to change", v.Line);
            // With modifiers of the entry's own, the one it came from may be gone.
            (radius, radiusLine, sameRadius) = (size, v.Line, own == size);
        });

        List<Chosen> mods = [], implicits = [];
        bool hasMods = false, hasImplicits = false;
        Field("mods", v =>
        {
            if (ModsMadeInCode(stock)) throw new ForgeError("this unique's modifiers are made by the game's code and can't be listed", v.Line);
            mods = Read(WantedList(v, "mods"), stock, type, false, errors);
            hasMods = true;
        });
        Field("implicits", v =>
        {
            implicits = Read(WantedList(v, "implicits"), stock, type, true, errors);
            hasImplicits = true;
        });

        int? wantedSockets = null;
        int socketsLine = line;
        // Hidden modifiers, enchantments and sockets: each a pool of one, the only place a unique names another section.
        var extra = new List<(ModCatalog.Mod Mod, ModSection Section, int Line)>();
        // Every modifier whose numbers the server has to know, and whether it is in the implicit section.
        var rolled = new List<(Chosen Mod, bool Implicit)>();
        void Rolls(Chosen mod, bool isImplicit)
        {
            // Without the patch the server rolls a pool's modifier in its own range: a different one would be lost without a word.
            if (ServerHooks.Patched || mod.Ranges.SequenceEqual(Ranges(mod.Mod, null, false))) rolled.Add((mod, isImplicit));
            else errors.Add(new($"changing the numbers of a random, hidden or enchantment modifier {ServerHooks.Missing}; without it only "
                + $"\"{string.Join(" / ", _text.Word(Ranges(mod.Mod, null, false)))}\" works", mod.From.Line));
        }
        void Alone(Chosen mod, ModSection section)
        {
            Rolls(mod, false);
            extra.Add((mod.Mod, section, mod.From.Line));
        }
        foreach (var mod in mods.Concat(implicits).Where(m => m.From.Hidden)) Alone(mod, ModSection.Hidden);
        Field("enchants", v =>
        {
            foreach (var mod in Read(WantedList(v, "enchants"), stock with { Mods = [], Implicits = [], Ranges = null }, type, true, errors))
                Alone(mod, ModSection.Enchant);
        });

        var pools = new List<(UniqueCatalog.RollGroup Group, int Line)>();
        bool hasPools = false;
        Field("random", v =>
        {
            if (ModsMadeInCode(stock)) throw new ForgeError("this unique's modifiers are made by the game's code and can't be listed", v.Line);
            hasPools = true;
            if (v.Value is string none && none.Equals("none", StringComparison.OrdinalIgnoreCase)) return;
            if (v.Value is not List<TomlValue> list || list.Any(p => p.Value is not TomlTable))
                throw new ForgeError($"random modifiers are written [[uniques.{key}.random]] with count and modifiers below it", v.Line);
            for (int i = 0; i < list.Count; i++)
                try { pools.Add((Pool((TomlTable)list[i].Value, list[i].Line, i), list[i].Line)); } catch (ForgeError e) { errors.Add(e); }
        });

        UniqueCatalog.RollGroup Pool(TomlTable table, int at, int index)
        {
            foreach (var (name, value) in table.Items)
                if (!PoolFields.Contains(name, StringComparer.OrdinalIgnoreCase))
                    errors.Add(new($"random modifiers have {string.Join(", ", PoolFields)}, not \"{name}\"", value.Line));
            if (!table.Items.TryGetValue("modifiers", out var listed)) throw new ForgeError("random modifiers need modifiers = [ ... ]", at);
            int count = table.Items.TryGetValue("count", out var c) ? Whole(c, "count", 0, 50) : 1;
            int? high = table.Items.TryGetValue("high_level", out var h) ? Whole(h, "high_level", 1, 100) : null;
            int? highCount = table.Items.TryGetValue("high_level_count", out var hc) ? Whole(hc, "high_level_count", 0, 50) : null;
            if (high is null != highCount is null) throw new ForgeError("high_level and high_level_count go together", at);
            var section = ModSection.Explicit;
            if (table.Items.TryGetValue("section", out var s))
                section = Text(s, "section").ToLowerInvariant() switch
                {
                    "explicit" => ModSection.Explicit, "implicit" => ModSection.Implicit, "enchant" => ModSection.Enchant, "hidden" => ModSection.Hidden,
                    _ => throw new ForgeError("section is explicit, implicit, enchant or hidden", s.Line),
                };
            bool isImplicit = section == ModSection.Implicit;
            // The pool's own modifiers first: two pools of a unique can have different ones with the same words.
            var groups = stock.RollGroups ?? [];
            string[] own = [.. (index < groups.Length ? groups[index].Options : []).Concat(groups.SelectMany(g => g.Options)).Distinct()];
            var options = Read(WantedList(listed, "modifiers"), isImplicit ? stock with { Implicits = own } : stock with { Mods = own }, type, isImplicit, errors);
            if (options.Count == 0 && count > 0 && errors.Count == before) throw new ForgeError("this list of random modifiers is empty", listed.Line);
            foreach (var option in options) Rolls(option, isImplicit);
            foreach (var twice in options.GroupBy(o => o.Mod.Id).Where(g => g.Count() > 1))
                errors.Add(new($"{twice.Key} is in this list twice; give it a weight instead", twice.Last().From.Line));
            return new(count, [.. options.Select(o => o.Mod.Id)], high, highCount, options.All(o => o.From.Weight == 1) ? null : [.. options.Select(o => o.From.Weight)])
            {
                Section = section,
            };
        }

        List<(string Original, string Foulborn)>? foulborn = null;
        Field("foulborn", v =>
        {
            if (!(v.Value is string none && none.Equals("none", StringComparison.OrdinalIgnoreCase)) && v.Value is not List<TomlValue>)
                throw new ForgeError("foulborn needs a list: [ { replaces = \"...\", with = \"...\" }, ]", v.Line);
            var pairs = StockFoulborn(stock);
            var originals = Originals(stock, pairs);
            var swaps = pairs.Select(p => _mods.GetValueOrDefault(p.Foulborn)).OfType<ModCatalog.Mod>().Distinct().ToList();
            var current = hasMods ? mods.Where(m => !m.From.Hidden).Select(m => (m.Mod, m.Ranges)).ToList()
                : [.. stock.Mods.Select(id => _mods.GetValueOrDefault(id)).OfType<ModCatalog.Mod>().Select(m => (Mod: m, Ranges: Ranges(m, stock, false)))];
            var drawn = (hasPools ? pools.Select(p => p.Group) : stock.RollGroups ?? []).Where(g => g.Section == ModSection.Explicit)
                .SelectMany(g => g.Options).Distinct().Select(id => _mods.GetValueOrDefault(id)).OfType<ModCatalog.Mod>()
                .Select(m => (Mod: m, Ranges: rolled.FirstOrDefault(r => r.Mod.Mod == m && !r.Implicit).Mod?.Ranges ?? Ranges(m, stock, false)));
            var candidates = originals.Select(o => (Mod: o.Key, Ranges: o.Value)).Concat(current).Concat(drawn).ToList();
            var result = new List<(string, string)>();
            foreach (var entry in v.Value as List<TomlValue> ?? [])
                try
                {
                    if (entry.Value is not TomlTable pair || !pair.Items.TryGetValue("replaces", out var replaces) || !pair.Items.TryGetValue("with", out var with)
                        || pair.Items.Count > 2) throw new ForgeError("an entry of foulborn is { replaces = \"...\", with = \"...\" }", entry.Line);
                    var original = Original(OneWanted(replaces, "replaces"));
                    var chosen = Choose(OneWanted(with, "with"), swaps, [], stock with { Mods = [.. swaps.Select(m => m.Id)], Ranges = null }, type, false, false)!;
                    rolled.Add((chosen, false));
                    if (!result.Contains((original.Id, chosen.Mod.Id))) result.Add((original.Id, chosen.Mod.Id));
                }
                catch (ForgeError e) { errors.Add(e); }
            // The game lists a few pairs whose modifiers it doesn't have.
            bool same = result.SequenceEqual(pairs.Where(p => _mods.GetValueOrDefault(p.Original) is not null && _mods.GetValueOrDefault(p.Foulborn) is not null))
                && rolled.Where(r => swaps.Contains(r.Mod.Mod)).All(r => r.Mod.Ranges.SequenceEqual(Ranges(r.Mod.Mod, null, false)));
            if (same) return;
            if (!ServerHooks.Patched) throw new ForgeError($"changing foulborn {ServerHooks.Missing}", v.Line);
            foulborn = result;

            ModCatalog.Mod Original(Wanted wanted)
            {
                if (wanted.Id is { } id)
                    return candidates.FirstOrDefault(m => m.Mod.Id == id).Mod ?? throw new ForgeError($"this unique has no modifier with the id \"{id}\" to replace", wanted.Line);
                var read = ModText.Read(wanted.Words!);
                return candidates.FirstOrDefault(m => ModText.Same(Worded(m.Ranges), read)).Mod
                    ?? candidates.FirstOrDefault(m => Worded(m.Ranges).Key == read.Key).Mod
                    ?? throw new ForgeError($"this unique has no modifier \"{OneLine(wanted.Words!)}\" to replace"
                        + Near(wanted.Words!, candidates.Select(m => OneLine(string.Join("\n", _text.Word(m.Ranges)))).Where(t => t.Length > 0)), wanted.Line);
            }
        });
        Sockets();

        void Sockets()
        {
            int? count = null;
            bool linked = false, white = false;
            int at = line;
            Field("sockets", v => { count = Whole(v, "sockets", 0, 6); at = v.Line; });
            Field("linked", v => { linked = Flag(v, "linked"); at = v.Line; });
            Field("white_sockets", v => { white = Flag(v, "white_sockets"); at = v.Line; });
            if (count is null && !linked && !white) return;
            if (!type.Components.Contains("Sockets")) { errors.Add(new($"a {type.Name} can't have sockets", at)); return; }
            if (linked && white) { errors.Add(new("linked = true can't go with white_sockets (the game has no such modifier)", at)); return; }
            (wantedSockets, socketsLine) = (count, at);
            void Add(string stat, int value, string wrong)
            {
                if (_mods.Values.FirstOrDefault(m => m.Stats.Count == 1 && m.Stats[0].Name.Equals(stat, StringComparison.OrdinalIgnoreCase)
                    && m.RangeAt(0) == (value, value)) is { } mod) extra.Add((mod, ModSection.Hidden, at));
                else errors.Add(new(wrong, at));
            }
            if (linked) Add("local_six_linked_random_sockets", 1, "the game has no modifier for linked sockets");
            else if (count == 0) Add("local_has_no_sockets", 1, "the game has no modifier for no sockets");
            else if (count is { } n) Add("local_has_X_sockets", n, $"the game has no modifier for {n} sockets (0, 1, 2, 3 and 6 work)");
            if (white) Add("local_all_sockets_are_white", 1, "the game has no modifier for white sockets");
        }

        Field("item_art", v =>
        {
            string name = Text(v, "item_art");
            if (_art.TryGetValue(stockItem.VisualIdentity, out var own)
                && (own.Id.Equals(name, StringComparison.OrdinalIgnoreCase) || own.File.Equals(ArtPath(name), StringComparison.OrdinalIgnoreCase))) return;
            if (!_artById.TryGetValue(name, out var art) && !_artByFile.TryGetValue(ArtPath(name), out art))
                throw new ForgeError($"no item in the game uses the art \"{name}\"", v.Line);
            definition = definition with { VisualIdentityHash = art.Hash, VisualIdentityId = null };
        });
        Field("flavor_text", v =>
        {
            string words = Text(v, "flavor_text").Replace("\r", "").TrimEnd('\n');
            if (!_art.TryGetValue(stockItem.VisualIdentity, out var art) || FlavourOf(art.Id) is not { } old)
                throw new ForgeError("this unique has no flavour text in the game to change", v.Line);
            if (old.Text.TrimEnd('\n') == words) return;
            if (definition.VisualIdentityHash != stock.VisualIdentityHash)
                throw new ForgeError("flavour text comes with the art, so item_art and flavor_text can't both change", v.Line);
            flavour = (old.Hash, words);
        });
        if (errors.Count > before) return null;

        // The fractured modifiers are the first ones of the list.
        var shown = mods.Where(m => !m.From.Hidden).OrderByDescending(m => m.From.Fractured).ToList();
        var shownImplicits = implicits.Where(m => !m.From.Hidden).ToList();
        var ranges = (stock.Ranges ?? []).Where(r => r.Implicit ? !hasImplicits && movedTo is null : !hasMods).ToList();
        var byWords = rolled.Select(r => r.Mod).Concat(mods).Concat(implicits).Where(m => m.From.Words is not null).Select(m => m.Mod.Id).ToHashSet(StringComparer.Ordinal);
        rolled.InsertRange(0, [.. shown.Select(m => (m, false)), .. shownImplicits.Select(m => (m, true))]);
        foreach (bool isImplicit in new[] { false, true })
            foreach (var twice in rolled.Where(r => r.Implicit == isImplicit).Select(r => r.Mod).GroupBy(m => m.Mod.Id))
            {
                var own = twice.First();
                ranges.RemoveAll(r => r.Mod == twice.Key && r.Implicit == isImplicit);
                if (twice.FirstOrDefault(m => !m.Ranges.SequenceEqual(own.Ranges)) is { } other)
                    errors.Add(new($"two modifiers use {twice.Key} with different values; give one of them another id", other.From.Line));
                for (int i = 0; i < own.Ranges.Count; i++)
                    if (own.Mod.RangeAt(i) != (own.Ranges[i].Min, own.Ranges[i].Max))
                        ranges.Add(new(own.Mod.Id, i, own.Ranges[i].Min, own.Ranges[i].Max, isImplicit));
            }
        if (hasMods) definition = definition with { Mods = [.. shown.Select(m => m.Mod.Id)], Fractured = (byte)shown.Count(m => m.From.Fractured) };
        if (hasImplicits) definition = definition with { Implicits = [.. shownImplicits.Select(m => m.Mod.Id)] };
        if (sameRadius && Make(definition with { Ranges = ranges.Count > 0 ? [.. ranges] : null }) is { } plain && RadiusOf(plain) == radius) radius = null;
        if (radius is { } reach)
        {
            // On the modifier that has it, on one more where none does, and on those a Foulborn version gets instead.
            if (!definition.Mods.Any(HasRadius)) definition = definition with { Mods = [.. definition.Mods, RadiusMod] };
            var swapped = (foulborn ?? StockFoulborn(stock)).Where(p => HasRadius(p.Foulborn)).ToList();
            if (swapped.Count > 0 && ServerHooks.Patched) foulborn ??= [.. StockFoulborn(stock)];
            foreach (string id in ModifiersOf(definition).Concat(swapped.Select(p => p.Foulborn)).Where(HasRadius).Distinct(StringComparer.Ordinal))
            {
                var mod = _mods[id];
                int at = RadiusAt(mod);
                ranges.RemoveAll(r => r.Mod == mod.Id && r.Stat == at && !r.Implicit);
                if (mod.RangeAt(at) != (reach, reach)) ranges.Add(new(mod.Id, at, reach, reach, false));
            }
        }
        bool HasRadius(string id) => _mods.TryGetValue(id, out var mod) && RadiusAt(mod) >= 0;
        definition = definition with { Ranges = ranges.Count > 0 ? [.. ranges] : null };
        // A pool can't add a modifier the item has already: the server would then not make the item at all.
        var present = definition.Mods.Concat(definition.Implicits ?? type.Implicits?.Select(m => m.Id) ?? []).ToHashSet(StringComparer.Ordinal);
        foreach (var (mod, _, at) in extra)
            if (!present.Add(mod.Id)) errors.Add(new($"{mod.Id} is on this unique twice", at));
        // The server makes no item at all when a pool is too small for its count once what the item has is taken out.
        for (int i = 0; i < pools.Count; i++)
        {
            var (pool, at) = pools[i];
            int draws = Math.Max(pool.Count, pool.HighLevelCount ?? 0);
            var free = pool.Options.Where(o => !present.Contains(o)).ToHashSet(StringComparer.Ordinal);
            int taken = pools.Take(i).Sum(p => Math.Min(Math.Max(p.Group.Count, p.Group.HighLevelCount ?? 0), p.Group.Options.Count(free.Contains)));
            if (free.Count - taken < draws)
                errors.Add(new($"{draws} random modifiers can't always be drawn: only {Math.Max(0, free.Count - taken)} of these {pool.Options.Length} are sure to be free", at));
        }
        if (extra.Count > 0 || hasPools)
            definition = definition with
            {
                RollGroups = extra.Count + pools.Count == 0 && hasPools ? null : [.. hasPools ? pools.Select(p => p.Group) : stock.RollGroups ?? [], .. extra.Select(e => new UniqueCatalog.RollGroup(1, [e.Mod.Id]) { Section = e.Section })],
            };
        // A variant can name another base than its unique, which keeps the unique's own key for drops.
        if (movedTo is not null) definition = definition with { Variants = [new("", movedTo, [], 1)] };
        if (errors.Count > before) return null;
        if (Make(definition) is not { } result)
        {
            errors.Add(new("the server can't make this item", line));
            return null;
        }
        if (radius is { } expected && RadiusOf(result) != expected)
        {
            errors.Add(new("the server's code gives this jewel its radius, so it can't change", radiusLine));
            return null;
        }
        // The sockets come from modifiers, which the base can limit (a helmet has at most 4).
        if (wantedSockets is { } sockets && result.Sockets.Count != sockets)
        {
            errors.Add(new($"with these settings a {type.Name} gets {result.Sockets.Count} sockets, not {sockets}", socketsLine));
            return null;
        }
        // The stock requirement written again is no change, unless something else here moves it.
        int needs = ItemModStats.LevelRequirement(result, type.DropLevel, _items.Mods);
        bool varies = definition.RollGroups?.Any(g => g.Options.Length > 1) == true;
        if (level is { } wanted) { if (needs == wanted && !varies) level = null; }
        // A modifier taken for its values brings the level of its tier: the unique keeps what it needed.
        else if (stock.RollGroups is null && stock.Variants is null && !varies
            && ItemModStats.LevelRequirement(stockItem, type.DropLevel, _items.Mods) is var needed && needs > needed) level = needed;
        return new(key, definition, level, movedTo, flavour, newTitle) { Foulborn = foulborn, ByWords = byWords, Limit = limit };
    }

    static readonly string[] PoolFields = ["count", "modifiers", "high_level", "high_level_count", "section"];

    static string Unknown(string name) => name.ToLowerInvariant() switch
    {
        "links" => "is not supported: linked = true links every socket the base can have",
        "str_requirement" or "dex_requirement" or "int_requirement" => "belongs to its base: change it for every item of that base with [bases.its_base]",
        "limited_to" or "jewel_limit" => "is called limit here",
        "item_model" => "is not supported: the 3D model comes with item_art",
        "flavour_text" => "is spelled flavor_text here",
        _ => "is not something a unique has" + Near(name, Fields),
    };

    internal static List<Wanted> WantedList(TomlValue value, string name)
    {
        var result = new List<Wanted>();
        if (value.Value is string single && single.Equals("none", StringComparison.OrdinalIgnoreCase)) return result;
        if (value.Value is not List<TomlValue> list) throw new ForgeError($"{name} needs a list: [ \"...\", \"...\" ]", value.Line);
        foreach (var item in list) result.Add(OneWanted(item, name));
        return result;
    }

    internal static Wanted OneWanted(TomlValue item, string name)
    {
        switch (item.Value)
        {
            case string words when words.Trim().Length > 0: return new(words, null, false, false, item.Line);
            case TomlTable table:
                string[] known = name switch
                {
                    "mods" => ["mod", "id", "hidden", "fractured"], "modifiers" => ["mod", "id", "weight"],
                    "replaces" or "with" => ["mod", "id"], _ => ["mod", "id", "hidden"],
                };
                foreach (string key in table.Items.Keys)
                    if (!known.Contains(key, StringComparer.OrdinalIgnoreCase))
                        throw new ForgeError($"an entry of {name} has {string.Join(", ", known)}, not \"{key}\"", item.Line);
                string mod = table.Items.TryGetValue("mod", out var m) ? Text(m, "mod").Trim() : "";
                string id = table.Items.TryGetValue("id", out var i) ? Text(i, "id").Trim() : "";
                if (mod.Length == 0 && id.Length == 0) throw new ForgeError("a modifier needs mod = \"...\" or id = \"...\"", item.Line);
                bool hidden = table.Items.TryGetValue("hidden", out var h) && Flag(h, "hidden");
                bool fractured = table.Items.TryGetValue("fractured", out var f) && Flag(f, "fractured");
                if (fractured && hidden) throw new ForgeError("a hidden modifier can't be fractured", item.Line);
                int weight = table.Items.TryGetValue("weight", out var w) ? Whole(w, "weight", 1, 1_000_000) : 1;
                return new(mod.Length == 0 ? null : mod, id.Length == 0 ? null : id, hidden, fractured, item.Line, weight);
            default: throw new ForgeError($"an entry of {name} is the modifier's text in quotes, or {{ mod = \"...\" }}", item.Line);
        }
    }

    List<Chosen> Read(List<Wanted> wanted, UniqueCatalog.Definition stock, ItemCatalog.BaseType type, bool isImplicit, List<ForgeError> errors)
    {
        var own = (isImplicit ? stock.Implicits ?? _implicits.GetValueOrDefault(stock.BaseTypeId) ?? [] : stock.Mods)
            .Select(id => _mods.GetValueOrDefault(id)).OfType<ModCatalog.Mod>().ToList();
        var used = new HashSet<string>(StringComparer.Ordinal);
        // Modifiers written as the game has them are taken first, so an edited line can't take another line's modifier.
        var result = new Chosen?[wanted.Count];
        for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < wanted.Count; i++)
            {
                if (result[i] is not null) continue;
                try
                {
                    result[i] = Choose(wanted[i], own, used, stock, type, isImplicit, unchangedOnly: pass == 0);
                    if (result[i] is { } chosen) used.Add(chosen.Mod.Id);
                }
                catch (ForgeError e) { errors.Add(e); }
            }
        return [.. result.OfType<Chosen>()];
    }

    Chosen? Choose(Wanted wanted, List<ModCatalog.Mod> own, HashSet<string> used, UniqueCatalog.Definition stock, ItemCatalog.BaseType type,
        bool isImplicit, bool unchangedOnly)
    {
        if (wanted.Id is { } id)
        {
            if (unchangedOnly && own.All(m => m.Id != id)) return null;
            if (_mods.GetValueOrDefault(id) is not { } named)
            {
                // The game lists a few modifiers the client's data lacks; the server skips them too.
                throw new ForgeError($"there is no modifier with the id \"{id}\"", wanted.Line);
            }
            var ranges = Ranges(named, stock, isImplicit);
            if (wanted.Words is null) return new(named, ranges, wanted);
            if (_text.Fit(ranges, wanted.Words) is { } fitted) return new(named, fitted, wanted);
            throw new ForgeError($"{id} can't read \"{OneLine(wanted.Words)}\"; it is \"{string.Join(" / ", _text.Word(ranges))}\"", wanted.Line);
        }
        var read = ModText.Read(wanted.Words!);
        var free = own.Where(m => !used.Contains(m.Id)).Select(m => (Mod: m, Ranges: Ranges(m, stock, isImplicit))).ToList();
        foreach (var (mod, ranges) in free)
            if (ModText.Same(Worded(ranges), read)) return new(mod, ranges, wanted);
        if (unchangedOnly) return null;
        foreach (var (mod, ranges) in free)
            if (_text.Fit(ranges, wanted.Words!) is { } fitted) return new(mod, fitted, wanted);

        // Any other modifier of the game (or of another mod) with the stats the words mean; its other stats are put at 0.
        bool local = type.Components.Contains("Weapon") || type.Components.Contains("Armour");
        (ModCatalog.Mod Mod, List<StatRange> Ranges)? best = null;
        (int, int, int, int, long, int) bestScore = default;
        foreach (var reading in _text.Readings(wanted.Words!, null))
        {
            var needed = reading.Where(r => r is not { Min: 0, Max: 0 }).ToList();
            if (needed.Count == 0 || needed.Any(r => !_byStat.ContainsKey(r.Stat))) continue;
            foreach (var mod in _byStat[needed.MinBy(r => _byStat[r.Stat].Count).Stat])
            {
                // One that does more than its stats would bring that along.
                if (mod.GrantedEffects > 0 || mod.BuffTemplate is not null || mod.MonsterOnDeath.Length > 0) continue;
                if (!needed.All(r => mod.Stats.Any(s => s.Name == r.Stat))) continue;
                int others = mod.Stats.Count(s => reading.All(r => r.Stat != s.Name));
                int wrongScope = mod.Stats.Any(s => s.Local && needed.Any(r => r.Stat == s.Name)) == local ? 0 : 1;
                int kind = (mod.Domain == type.ModDomain ? 0 : mod.Domain == 1 ? 1 : 2) * 2 + (mod.GenerationType is 1 or 2 or 3 ? 0 : 1);
                // The client shows the modifier's own range with Alt, so the one whose range is the nearest; then the lowest level.
                long far = 0;
                for (int i = 0; i < mod.Stats.Count; i++)
                    if (needed.FirstOrDefault(r => r.Stat == mod.Stats[i].Name) is { Stat: not null } r)
                        far += Math.Abs((long)mod.RangeAt(i).Min - r.Min) + Math.Abs((long)mod.RangeAt(i).Max - r.Max);
                var score = (wrongScope, others, used.Contains(mod.Id) ? 1 : 0, kind, far, mod.Level);
                if (best is not null && score.CompareTo(bestScore) >= 0) continue;
                var ranges = Carried(mod, reading);
                if (!ModText.Same(Worded(ranges), read)) continue;
                (best, bestScore) = ((mod, ranges), score);
            }
        }
        if (best is { } found) return new(found.Mod, found.Ranges, wanted);
        // No modifier has just these: a row of Item Forge's own gets them.
        var effects = new Effects(_slots, own.SelectMany(m => m.Stats).Select(s => s.Name), Effects.Usual(type.ModDomain, [type.Tags as IReadOnlySet<string> ?? type.Tags.ToHashSet(StringComparer.Ordinal)]), local, _reading, _warnings);
        if (_text.Compose(wanted.Words!, null, effects.Pick, out _) is { } stats)
        {
            var mod = _slots.Mod(_slots.Take($"uniques.{_reading}", stats, type.ModDomain, null, replaces: false, beyond: false, wanted.Line));
            return new(mod, Ranges(mod, null, false), wanted);
        }
        throw new ForgeError($"no modifier in the game reads \"{OneLine(wanted.Words!)}\"{Suggest(read)}", wanted.Line);
    }

    internal static string OneLine(string text) => text.Replace("\r", "").Trim().Replace("\n", " / ");

    /// <summary>A modifier's other stats: 0 for one the item would show, its own value for one nothing describes (a
    /// hidden part of how it works).</summary>
    List<StatRange> Carried(ModCatalog.Mod mod, List<StatRange> reading) => [.. Ranges(mod, null, false).Select(s =>
        reading.FirstOrDefault(r => r.Stat == s.Stat) is { Stat: not null } r ? r : _text.Described(s.Stat) ? new(s.Stat, 0, 0) : s)];

    Dictionary<string, string>? _wordings;

    string Suggest(ModText.Line line)
    {
        if (_wordings is null)
        {
            _wordings = new(StringComparer.Ordinal);
            foreach (var mod in _mods.Values.Where(m => m.Domain is 1 or 2 or 10 or 11 && m.GenerationType is 1 or 2 or 3 or 5 or 10))
                foreach (string words in _text.Word(Ranges(mod, null, false))) _wordings.TryAdd(ModText.Read(words).Key, words);
        }
        return Nearest(line.Key, _wordings.Keys) is { } key ? $" (did you mean \"{_wordings[key]}\"?)" : "";
    }

    internal static string Near(string name, IEnumerable<string> names) => Nearest(name, names) is { } found ? $" (did you mean \"{found}\"?)" : "";

    /// <summary>The name that shares the most letter pairs, or null when none is close.</summary>
    internal static string? Nearest(string name, IEnumerable<string> names)
    {
        static HashSet<(char, char)> Pairs(string s) => [.. s.ToLowerInvariant().Zip(s.ToLowerInvariant().Skip(1))];
        var mine = Pairs(name);
        if (mine.Count == 0) return null;
        var (best, score) = names.Select(n =>
        {
            var pairs = Pairs(n);
            return (n, 2.0 * pairs.Count(mine.Contains) / (pairs.Count + mine.Count));
        }).MaxBy(x => x.Item2);
        return score >= 0.6 ? best : null;
    }

    internal static string Text(TomlValue v, string name) => v.Value as string ?? throw new ForgeError($"{name} needs text in quotes", v.Line);
    static bool Flag(TomlValue v, string name) => v.Value as bool? ?? throw new ForgeError($"{name} is true or false", v.Line);
    internal static int Whole(TomlValue v, string name, int min, int max) => v.Value is long n && n >= min && n <= max ? (int)n
        : throw new ForgeError($"{name} is a whole number from {min} to {max}", v.Line);

    internal static IEnumerable<(string Name, int Line)> Words(TomlValue v, string name) => v.Value switch
    {
        string s when s.Equals("none", StringComparison.OrdinalIgnoreCase) => [],
        string s => [(s, v.Line)],
        List<TomlValue> list => list.Select(i => (Text(i, name), i.Line)),
        _ => throw new ForgeError($"{name} needs a list of names", v.Line),
    };
}
