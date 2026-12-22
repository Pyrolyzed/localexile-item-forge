using System.Text;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace ItemForge;

/// <summary>Writes how many prefixes and suffixes a rare item of each type can have as TOML, and reads it back.</summary>
public sealed class ItemTypes
{
    const string MaxPrefixes = "max_prefixes", MaxSuffixes = "max_suffixes";

    public static readonly string[] Fields = [MaxPrefixes, MaxSuffixes];

    /// <summary>The most of each kind a file can ask for.</summary>
    public const int Most = 10;

    /// <param name="Bases">One base item of each of the game's classes it stands for, to ask the server about.</param>
    sealed record ItemType(string Key, string Name, IReadOnlyList<ItemCatalog.BaseType> Bases);

    /// <summary>What a file says of a type of items: null where it leaves the game's own.</summary>
    public sealed record Limits(string Key, IReadOnlyList<ItemCatalog.BaseType> Bases, int? Prefixes, int? Suffixes);

    readonly SortedDictionary<string, ItemType> _types = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> Keys => _types.Keys;

    public ItemTypes(ItemCatalog items, ItemRolls rolls)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in ClientTables.Table("ItemClasses")) names[row.Text("Id") ?? ""] = row.Text("Name") ?? "";
        foreach (var type in items.All.GroupBy(t => t.Class))
            // Flasks, tinctures and charms are never rare, and nothing crafts what can't be modified.
            if (type.Key is not ("AnimalCharm" or "") && type.FirstOrDefault(t => t.Supported && !t.Unmodifiable && t.Components.Contains("Mods")
                && !t.Components.Contains("Flask") && !t.Components.Contains("Tincture") && rolls.Pool(t, 100).Count > 0) is { } one)
            {
                // Maps are of two classes: the ones of a tier that drop now, and the older ones of an area.
                string key = Bases.KeyOfClass(type.Key == "MapKey" ? "Map" : type.Key);
                _types[key] = _types.TryGetValue(key, out var same) ? same with { Bases = [.. same.Bases, one] }
                    : new(key, names.GetValueOrDefault(type.Key) is { Length: > 0 } name ? name : type.Key, [one]);
            }
    }

    public Dictionary<string, string> Write()
    {
        var text = new StringBuilder("# Written by Item Forge: changes here are lost. To change a type of items, copy its [header] and the lines to change\n"
            + "# into a .toml file in the edits folder. These are the most prefixes and suffixes a rare item can have.\n");
        foreach (var type in _types.Values)
        {
            var (prefixes, suffixes) = ServerItemTypes.Stock(type.Bases[0]);
            text.Append($"\n# {type.Name}\n[item_types.{type.Key}]\n{MaxPrefixes} = {prefixes}\n{MaxSuffixes} = {suffixes}\n");
        }
        return new() { ["item_types.toml"] = text.ToString() };
    }

    public Limits? Read(string key, TomlTable fields, int line, List<ForgeError> errors)
    {
        if (!_types.TryGetValue(key, out var type))
        {
            errors.Add(new($"there is no type of items \"{key}\" that can be rare: the ones in ../reference/item_types can{Uniques.Near(key, _types.Keys)}", line));
            return null;
        }
        int before = errors.Count;
        int? prefixes = null, suffixes = null;
        foreach (var (name, value) in fields.Items)
            try
            {
                switch (name.ToLowerInvariant())
                {
                    case MaxPrefixes: prefixes = Uniques.Whole(value, MaxPrefixes, 0, Most); break;
                    case MaxSuffixes: suffixes = Uniques.Whole(value, MaxSuffixes, 0, Most); break;
                    default: throw new ForgeError($"\"{name}\" is not something a type of items has{Uniques.Near(name, Fields)}", value.Line);
                }
            }
            catch (ForgeError e) { errors.Add(e); }
        return errors.Count > before ? null : new(type.Key, type.Bases, prefixes, suffixes);
    }
}

/// <summary>
/// Makes the server keep to the changed limits. It already adds an item's own "+1 Prefix Modifier allowed" (Simplex Amulets) to
/// the limit of its type wherever something rolls or crafts, so items of a changed type get such a modifier from
/// <see cref="GameEvents.ItemExtraMods"/>. It is never saved with the item, and <see cref="Sent"/> keeps it from the client.
/// </summary>
public sealed class ServerItemTypes : IDisposable
{
    [ThreadStatic] static bool s_asking;

    readonly string _owner;
    readonly Func<Item, IReadOnlyList<ItemMod>?>? _sentBefore, _sentOurs;
    readonly List<IDisposable> _registered = [];
    List<ItemTypes.Limits> _limits = [];
    string _applied = "";
    /// <summary>The hash of our modifier, which no other has.</summary>
    ushort _hash;
    /// <summary>Every modifier we ever gave: an item can still be on its way to the client with an earlier one.</summary>
    volatile ItemMod[] _ours = [];
    volatile IReadOnlyDictionary<string, IReadOnlyList<ItemMod>> _added = new Dictionary<string, IReadOnlyList<ItemMod>>();

    public ServerItemTypes(string owner)
    {
        _owner = owner;
        // The game sets Item.ExtraModsOf when its events are first used, which has to come before ours.
        _ = GameEvents.ItemExtraMods.Revision;
        _sentBefore = Item.ExtraModsOf;
        _sentOurs = Sent;
        Item.ExtraModsOf = _sentOurs;
    }

    /// <summary>The limits without our changes.</summary>
    public static (int Prefixes, int Suffixes) Stock(ItemCatalog.BaseType type)
    {
        s_asking = true;
        try { return Program.Rolls.RareMaxAffixes(ItemCatalog.Create(type) with { Mods = [] }); }
        finally { s_asking = false; }
    }

    public void Apply(List<ItemTypes.Limits> limits)
    {
        _limits = limits;
        Look();
    }

    /// <summary>Works the differences out again when the limits or the game's own, which are settings of the server, changed.</summary>
    /// <returns>Whether they did.</returns>
    public bool Look()
    {
        var more = new SortedDictionary<string, (int Prefixes, int Suffixes)>(StringComparer.Ordinal);
        foreach (var (limit, type) in _limits.SelectMany(l => l.Bases.Select(b => (l, b))))
        {
            var stock = Stock(type);
            var (prefixes, suffixes) = ((limit.Prefixes ?? stock.Prefixes) - stock.Prefixes, (limit.Suffixes ?? stock.Suffixes) - stock.Suffixes);
            if ((prefixes, suffixes) != (0, 0)) more[type.Class] = (prefixes, suffixes);
        }
        string now = string.Join(';', more.Select(m => $"{m.Key} {m.Value.Prefixes} {m.Value.Suffixes}"));
        // Another mod can have taken our modifier's hash since.
        if (now == _applied && (more.Count == 0 || Program.Items.Mods.ByHash(_hash)?.Id == Id)) return false;
        Clear();
        if (more.Count > 0)
        {
            var mods = Program.Items.Mods;
            ushort hash = ushort.MaxValue;
            while (hash > 0 && mods.ByHash(hash) is not null) hash--;
            _hash = hash;
            // Of no kind of item, so that nothing rolls it, and of level 0, so that no item needs a level for it.
            _registered.Add(ModCatalog.RegisterOverlay(_owner, new(-1, Id, hash, "", -1, 3, 0,
                [new(Stat.LocalMaximumPrefixesAllowedPlus, 0, 0, Local: true) { Scalable = false }, new(Stat.LocalMaximumSuffixesAllowedPlus, 0, 0, Local: true) { Scalable = false }])));
            _added = more.ToDictionary(m => m.Key, m => (IReadOnlyList<ItemMod>)[new(ModSection.Hidden, hash, [m.Value.Prefixes, m.Value.Suffixes])]);
            _ours = [.. _ours, .. _added.Values.SelectMany(m => m)];
            _registered.Add(GameEvents.ItemExtraMods.Add(_owner, Added));
        }
        _applied = now;
        return true;
    }

    string Id => _owner + "_item_type_limits";

    IReadOnlyList<ItemMod>? Added(Item item) => !s_asking && item.Rarity != ItemRarity.Unique && Program.Items.ByHash(item.TypeHash) is { } type
        ? _added.GetValueOrDefault(type.Class) : null;

    /// <summary>What the client is sent: it wouldn't know our modifier.</summary>
    IReadOnlyList<ItemMod>? Sent(Item item)
    {
        var extra = _sentBefore?.Invoke(item);
        var ours = _ours;
        bool Ours(ItemMod mod) => ours.Any(o => ReferenceEquals(o, mod));
        return extra is null || ours.Length == 0 || !extra.Any(Ours) ? extra : [.. extra.Where(m => !Ours(m))];
    }

    void Clear()
    {
        // The event first: what it gives has to be known to the last.
        for (int i = _registered.Count - 1; i >= 0; i--) _registered[i].Dispose();
        _registered.Clear();
        _applied = "";
    }

    public void Dispose()
    {
        Clear();
        if (ReferenceEquals(Item.ExtraModsOf, _sentOurs)) Item.ExtraModsOf = _sentBefore;
    }
}
