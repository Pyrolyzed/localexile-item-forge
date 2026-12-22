using System.Runtime.CompilerServices;
using System.Text;
using GameServer.Core;

namespace ItemForge;

/// <summary>
/// Stats every character has of its own, as it has its class's life and attributes: <c>[player]</c> for all of them,
/// <c>[player.&lt;class or ascendancy&gt;]</c> for some. They are no buff, item or passive: the server counts them with
/// the character's own stats (attributes, life, resistances...), and the character sheet shows the result.
/// </summary>
public sealed class BaseStats
{
    public static readonly string[] Fields = ["effects", "stats"];

    /// <summary>Stats for the characters of a class (<see cref="Class"/>, a Characters row) or an ascendancy (by its
    /// id), or for all of them when both are null.</summary>
    public sealed record Grant(string Key, int? Class, IReadOnlySet<string>? Ascendancies, (uint Key, int Value)[] Stats)
    {
        public bool For(int classRow, string? ascendancy) =>
            (Class is null || Class == classRow) && (Ascendancies is null || (ascendancy is not null && Ascendancies.Contains(ascendancy)));
    }

    readonly string[] _statIds;
    readonly Dictionary<string, int> _statRows = new(StringComparer.Ordinal);
    readonly ModText _text;
    readonly Dictionary<string, int> _classes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, HashSet<string>> _ascendancies = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(string Name, string Line)> _about = [];

    /// <param name="read">A client description file's text by its name, or null when it isn't there.</param>
    public BaseStats(Func<string, string?> read)
    {
        _statIds = [.. ClientTables.Table("Stats").Select(r => r.Text("Id") ?? "")];
        for (int i = 0; i < _statIds.Length; i++) _statRows.TryAdd(_statIds[i], i);
        _text = ModText.OfClient(Passives.TextFiles[0], read, ClientTables.Table("stat_descriptions").SelectMany(r => (r.Text("block") ?? "").Split('\n')));
        foreach (var row in ClientTables.Table("Characters"))
            if (row.Text("Name") is { Length: > 0 } name)
            {
                _classes[Uniques.Snake(name)] = row.Index;
                _about.Add((Uniques.Snake(name), $"{name}: {row.Int("BaseMaxLife")} life, {row.Int("BaseMaxMana")} mana, "
                    + $"{row.Int("BaseStrength")} Strength, {row.Int("BaseDexterity")} Dexterity, {row.Int("BaseIntelligence")} Intelligence"));
            }
        // An ascendancy goes by its id or its name, and a Legacy of Phrecia one by the name it had there too.
        foreach (var row in ClientTables.Table("Ascendancy"))
        {
            string id = row.Text("Id") ?? "";
            if (id.Length == 0) continue;
            foreach (string name in new[] { id, row.Text("Name"), row.Text("LeagueName") }.OfType<string>().Where(n => n.Length > 0).Select(Uniques.Snake).Distinct())
            {
                if (_classes.ContainsKey(name)) continue;
                if (!_ascendancies.TryGetValue(name, out var ids)) _ascendancies[name] = ids = new(StringComparer.OrdinalIgnoreCase);
                ids.Add(id);
            }
        }
    }

    /// <summary>What the effects and stats of a part give a character.</summary>
    public (uint Key, int Value)[] StatsOf(TomlTable from, List<ForgeError> errors)
    {
        var wanted = StatReader.Read(_text, [], 1, 1, 1, _statRows, "effects", "stats", (name, read) =>
        {
            if (!from.Items.TryGetValue(name, out var value)) return;
            try { read(value); } catch (ForgeError e) { errors.Add(e); }
        }, errors);
        return [.. wanted.Where(w => w.Value[0] != 0).Select(w => ((uint)_statRows[w.Key] + 1, (int)w.Value[0]))];
    }

    /// <summary>The reference file: name and text.</summary>
    public Dictionary<string, string> Write()
    {
        var text = new StringBuilder("""
            # Written by Item Forge: changes here are lost. Stats every character has of its own, besides its class's own
            # (below), go in [player] in a .toml file in the edits folder. They count as the class's own life and attributes
            # do: no buff, item or passive. [player.<class>] or [player.<ascendancy>] gives some characters more.
            #
            #   [player]
            #   effects = ["+50 to maximum Life", "+10% to all Elemental Resistances"]
            #   stats = { base_maximum_mana = 20 }
            #
            #   [player.marauder]
            #   effects = ["+20 to Strength"]
            #
            # The classes as the game has them:

            """);
        foreach (var (_, line) in _about) text.Append($"#   {line}\n");
        text.Append("#\n# Classes: ").Append(string.Join(", ", _classes.Keys)).Append('\n');
        text.Append("# Ascendancies: ").Append(string.Join(", ", _ascendancies.Keys.Order(StringComparer.OrdinalIgnoreCase))).Append('\n');
        return new() { ["player.toml"] = text.ToString() };
    }

    /// <summary>The grants of the [player] table: its own and one for each class or ascendancy in it.</summary>
    public List<Grant> Read(TomlTable player, int line, List<ForgeError> errors)
    {
        var grants = new List<Grant>();
        if (Grant("player", null, null, player) is { } all) grants.Add(all);
        foreach (var (name, value) in player.Items)
        {
            if (Fields.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            // What isn't a part is a mistake of [player] itself.
            if (value.Value is not TomlTable some) continue;
            string snake = Uniques.Snake(name);
            if (_classes.TryGetValue(snake, out int row)) { if (Grant($"player.{name}", row, null, some) is { } grant) grants.Add(grant); }
            else if (_ascendancies.TryGetValue(snake, out var ids)) { if (Grant($"player.{name}", null, ids, some) is { } grant) grants.Add(grant); }
            else errors.Add(new($"there is no class or ascendancy \"{name}\"{Uniques.Near(snake, [.. _classes.Keys, .. _ascendancies.Keys])}", value.Line));
        }
        return grants;

        Grant? Grant(string key, int? classRow, IReadOnlySet<string>? ascendancies, TomlTable from)
        {
            int before = errors.Count;
            foreach (var (name, value) in from.Items)
                if (value.Value is not TomlTable && !Fields.Contains(name, StringComparer.OrdinalIgnoreCase))
                    errors.Add(new($"\"{name}\" is not something [{key}] has" + (name.ToLowerInvariant() is "life" or "mana" or "strength" or "dexterity" or "intelligence"
                        ? $": write it as an effect, as effects = [\"+10 to {(name.ToLowerInvariant() is "life" or "mana" ? "maximum " : "")}{char.ToUpperInvariant(name[0])}{name[1..].ToLowerInvariant()}\"]"
                        : $": it has effects and stats{(classRow is null && ascendancies is null ? ", and [player.<class or ascendancy>]" : "")}{Uniques.Near(name, Fields)}"), value.Line));
                else if (value.Value is TomlTable && !Fields.Contains(name, StringComparer.OrdinalIgnoreCase) && classRow is not null | ascendancies is not null)
                    errors.Add(new($"[{key}.{name}]: a class or ascendancy has no parts of its own", value.Line));
            var stats = StatsOf(from, errors);
            if (errors.Count > before) return null;
            return stats.Length == 0 ? null : new(key, classRow, ascendancies, stats);
        }
    }
}

/// <summary>
/// Gives each character the stats of <see cref="BaseStats"/> that are for it, from its own area tick, and again whenever they
/// change or it changes class or ascendancy.
/// </summary>
public sealed class ServerBaseStats : IDisposable
{
    sealed class Seen { public int Generation = -1; public int Class = -1; public string? Ascendancy; }

    readonly ConditionalWeakTable<Player, Seen> _seen = new();
    readonly IDisposable _tick;
    volatile BaseStats.Grant[] _grants = [];
    volatile int _generation;
    volatile bool _stopped;
    string _applied = "";

    public ServerBaseStats(string owner) => _tick = GameEvents.AreaTick.Add(owner, GameEvents.Always(Tick));

    /// <summary>Puts these in place of the ones before; each character takes them at its next tick.</summary>
    public void Apply(IReadOnlyList<BaseStats.Grant> grants)
    {
        string now = string.Join('\n', grants.Select(g => $"{g.Key} {string.Join(',', g.Stats)}"));
        if (now == _applied) return;
        _applied = now;
        _grants = [.. grants];
        _generation++;
    }

    Task Tick(Player player, double _)
    {
        if (_stopped || player.Closed) return Task.CompletedTask;
        var seen = _seen.GetOrCreateValue(player);
        int generation = _generation, classRow = player.Character.ClassRow;
        string? ascendancy = player.Character.MainAscendancy.Selection?.Id;
        if (seen.Generation == generation && seen.Class == classRow && seen.Ascendancy == ascendancy) return Task.CompletedTask;
        bool first = seen.Generation < 0;
        (seen.Generation, seen.Class, seen.Ascendancy) = (generation, classRow, ascendancy);
        var sum = new Dictionary<uint, int>();
        foreach (var grant in _grants.Where(g => g.For(classRow, ascendancy)))
            foreach (var (key, value) in grant.Stats) sum[key] = sum.GetValueOrDefault(key) + value;
        if (first && sum.Count == 0) return Task.CompletedTask;
        // The ones given before end with the generation; given even when empty, so that the character's stats are built again.
        bool Mine() => !_stopped && _generation == generation && _seen.TryGetValue(player, out var now) && now.Generation == generation
            && now.Class == classRow && now.Ascendancy == ascendancy;
        Game.GainStandingStats(player, [.. sum.Select(s => (s.Key, s.Value))], Mine);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _stopped = true;
        _tick.Dispose();
    }
}
