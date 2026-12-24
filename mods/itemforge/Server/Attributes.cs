using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using GameServer.Core;

namespace ItemForge;

/// <summary>
/// What Strength, Dexterity and Intelligence give a character: the game's own bonuses with other numbers, and more of them,
/// as <c>[attributes.strength]</c>.
/// </summary>
public sealed class Attributes
{
    /// <summary>So much for each full number of points; a bonus the player turned off is 0 per 1.</summary>
    public readonly record struct Rate(decimal Gain, int Per);

    /// <param name="Rounds">Points short of a full step count as one: the game does so for evasion.</param>
    sealed record Bonus(string Field, string Shown, Rate Stock, bool Rounds, Func<Rate, IReadOnlyDictionary<string, string>> Formulas);

    sealed record Attribute(string Key, string Name, string TextId, Bonus[] Bonuses);

    static readonly Attribute[] All =
    [
        new("strength", "Strength", "StrengthDescription",
        [
            new("life", "+{0} Life", new(1, 2), false, r => new Dictionary<string, string> { ["char_strength_life_grant"] = $"suppressed == 1 ? 0 : floor({StepsOf("strength", r)})" }),
            // Iron Fortress gives another number in its place, which stays: the game's own is known by its value.
            new("melee_physical_damage", "+{0}% Melee Physical Damage", new(1, 5), false, r => new Dictionary<string, string>
            {
                ["melee_physical_damage_+%_from_strength"] = $"none == 1 ? 0 : code == floor(max(0, attribute) / 5) ? floor({StepsOf("max(0, attribute)", r)}) : code",
                ["strength_damage_bonus"] = $"disabled == 1 ? 0 : code == floor(max(0, strength) / 5) ? floor({StepsOf("max(0, strength)", r)}) : code",
            }),
        ]),
        new("dexterity", "Dexterity", "DexterityDescription",
        [
            // One formula is all of a character's base accuracy: the game's part from Dexterity goes and this one comes. The
            // Accuracy Mastery makes it half as much again.
            new("accuracy", "+{0} Accuracy", new(2, 1), false, r => new Dictionary<string, string>
            {
                ["accuracy_rating_base"] = $"no_dexterity_bonuses == 1 ? code : code - (dexterity_triple == 1 ? 3 : 2) * dexterity + floor({StepsOf("dexterity", r)} * (dexterity_triple == 1 ? 1.5 : 1))",
            }),
            new("evasion", "+{0}% Evasion", new(1, 5), true, r => new Dictionary<string, string>
            {
                ["evasion_rating_+%_from_dexterity"] = $"none == 1 ? 0 : floor({StepsOf($"(max(0, attribute) + {r.Per - 1})", r)})",
            }),
        ]),
        new("intelligence", "Intelligence", "IntelligenceDescription",
        [
            new("mana", "+{0} Mana", new(1, 2), false, r => new Dictionary<string, string> { ["char_intelligence_mana_grant"] = $"suppressed == 1 ? 0 : floor({StepsOf("intel", r)})" }),
            new("energy_shield", "+{0}% Energy Shield", new(1, 10), false, r => new Dictionary<string, string>
            {
                ["energy_shield_+%_from_intelligence"] = $"none == 1 ? 0 : floor({StepsOf("attribute", r)})",
            }),
        ]),
    ];

    /// <summary>In whole numbers: the server works some out with fractions that aren't exact, where 100 * 0.29 is less than 29.</summary>
    static string StepsOf(string of, Rate rate)
    {
        decimal gain = rate.Gain, over = 1;
        for (; gain != decimal.Truncate(gain) && over < 1_000_000; over *= 10) gain *= 10;
        return $"floor({of} / {rate.Per}) * {Steps.Show(gain)}{(over == 1 ? "" : $" / {Steps.Show(over)}")}";
    }

    static readonly Regex Written = new(@"^\s*(\d+(?:\.\d+)?)\s+per\s+(\d+)\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static IEnumerable<string> Keys => All.Select(a => a.Key);

    /// <summary>More of a bonus: these stats for every full number of points.</summary>
    /// <param name="Attribute">0 Strength, 1 Dexterity, 2 Intelligence.</param>
    public sealed record More(int Attribute, int Per, (uint Key, int Value)[] Stats);

    /// <summary>One changed attribute: the server's formulas, the extra bonuses and what the client says about it.</summary>
    /// <param name="Rates">The game's own bonuses that give something else now.</param>
    public sealed record Changed(string Key, IReadOnlyDictionary<string, Rate> Rates, IReadOnlyDictionary<string, string> Formulas, IReadOnlyList<More> More, string TextId, string Text);

    readonly BaseStats _stats;

    public Attributes(BaseStats stats) => _stats = stats;

    // ---- Writing ----

    public Dictionary<string, string> Write()
    {
        var text = new StringBuilder("""
            # Written by Item Forge: changes here are lost. What the attributes give a character. To change one, copy its [header]
            # and the lines to change into a .toml file in the edits folder. Lines left out stay as the game has them.
            #
            # A line says how much of its bonus so many points give:
            #
            #   "1 per 2"   1 for every full 2 points: 101 points give 50
            #   3           3 for every point, the same as "3 per 1"
            #   "0.5 per 1" half of one for every point; the total is rounded down
            #   0           nothing
            #
            # Whether that is a flat amount or a percentage goes by the line's name and can't change: life, accuracy and mana are
            # flat, melee_physical_damage, evasion and energy_shield are percentages (increased). The comment after each line
            # says what the game's own numbers give.
            #
            # For anything else, the other kind of a bonus included, add bonuses of your own. They are written as on items and
            # come on top of the lines above, once for every full "per" points:
            #
            #   [[attributes.intelligence.bonus]]
            #   per = 10
            #   effects = ["+2 to maximum Energy Shield"]
            #
            #   [[attributes.intelligence.bonus]]
            #   per = 20
            #   effects = ["1% increased maximum Mana"]
            #
            # With 200 Intelligence these give +40 to maximum Energy Shield and 10% increased maximum Mana. An attribute can have
            # any number of them. They can't raise attributes.

            """);
        foreach (var attribute in All)
        {
            text.Append($"\n[attributes.{attribute.Key}]\n");
            foreach (var bonus in attribute.Bonuses)
                text.Append($"{bonus.Field} = \"{Steps.Show(bonus.Stock.Gain)} per {bonus.Stock.Per}\"  # {string.Format(bonus.Shown, Steps.Show(bonus.Stock.Gain))} for every {(bonus.Stock.Per == 1 ? "point of" : bonus.Stock.Per.ToString())} {attribute.Name}{(bonus.Rounds ? "; points short of a full step count as one" : "")}\n");
        }
        return new() { ["attributes.toml"] = text.ToString() };
    }

    // ---- Reading ----

    /// <summary>A changed attribute, or null when it is as in the game or has a mistake.</summary>
    public Changed? Read(string key, TomlTable fields, int line, List<ForgeError> errors)
    {
        int at = Array.FindIndex(All, a => a.Key.Equals(key, StringComparison.OrdinalIgnoreCase)), before = errors.Count;
        if (at < 0)
        {
            errors.Add(new($"there is no attribute \"{key}\": there are {string.Join(", ", Keys)}", line));
            return null;
        }
        var attribute = All[at];
        string[] known = [.. attribute.Bonuses.Select(b => b.Field), "bonus"];
        var rates = attribute.Bonuses.ToDictionary(b => b.Field, b => b.Stock);
        var more = new List<More>();
        var shown = new List<string>();
        foreach (var (name, value) in fields.Items)
            try
            {
                if (name.Equals("bonus", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.Value is not List<TomlValue> list || list.Any(b => b.Value is not TomlTable))
                        throw new ForgeError($"more bonuses are written [[attributes.{attribute.Key}.bonus]] with per and effects below it", value.Line);
                    foreach (var one in list)
                        if (ReadMore(at, attribute, (TomlTable)one.Value, one.Line, shown, errors) is { } read) more.Add(read);
                }
                else if (attribute.Bonuses.FirstOrDefault(b => b.Field.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } bonus) rates[bonus.Field] = ReadRate(value, name);
                else throw new ForgeError($"{attribute.Name} has no \"{name}\": it has {string.Join(", ", known)}. What else it should give goes in [[attributes.{attribute.Key}.bonus]]{Uniques.Near(name, known)}", value.Line);
            }
            catch (ForgeError e) { errors.Add(e); }
        if (errors.Count > before) return null;
        var formulas = attribute.Bonuses.Where(b => rates[b.Field] != b.Stock).SelectMany(b => b.Formulas(rates[b.Field])).ToDictionary(f => f.Key, f => f.Value);
        if (formulas.Count + more.Count == 0) return null;
        var lines = attribute.Bonuses.Where(b => rates[b.Field].Gain != 0)
            .Select(b => $"{rates[b.Field].Per} {attribute.Name} = {string.Format(b.Shown, Steps.Show(rates[b.Field].Gain))}").Concat(shown).ToList();
        return new(attribute.Key, attribute.Bonuses.Where(b => rates[b.Field] != b.Stock).ToDictionary(b => b.Field, b => rates[b.Field]), formulas, more, attribute.TextId, lines.Count == 0 ? $"{attribute.Name} gives no bonuses" : string.Join("\n", lines));
    }

    static Rate ReadRate(TomlValue value, string name)
    {
        var rate = value.Value switch
        {
            long whole => new Rate(whole, 1),
            double real when Math.Abs(real) < 1e9 => new Rate((decimal)real, 1),
            string text when Written.Match(text) is { Success: true } m && m.Groups[2].Length < 7 && m.Groups[1].Length < 12 => new(Steps.Parse(m.Groups[1].Value), (int)Steps.Parse(m.Groups[2].Value)),
            _ => throw new ForgeError($"{name} is written \"1 per 2\", or as a number for each point", value.Line),
        };
        if (rate.Gain is < 0 or > 1_000_000) throw new ForgeError($"{name} gives from 0 to 1000000", value.Line);
        if (rate.Per is < 1 or > 100_000) throw new ForgeError($"{name} is per 1 to 100000 points", value.Line);
        return rate.Gain == 0 ? new(0, 1) : rate;
    }

    More? ReadMore(int at, Attribute attribute, TomlTable from, int line, List<string> shown, List<ForgeError> errors)
    {
        int before = errors.Count;
        foreach (var (name, value) in from.Items)
            if (name.ToLowerInvariant() is not ("per" or "effects" or "stats")) errors.Add(new($"a bonus has per, effects and stats, not \"{name}\"", value.Line));
        if (!from.Items.TryGetValue("per", out var points)) { errors.Add(new("a bonus needs per = the points it is for", line)); return null; }
        int per = 1;
        try { per = Uniques.Whole(points, "per", 1, 100_000); } catch (ForgeError e) { errors.Add(e); }
        var stats = _stats.StatsOf(from, errors);
        if (errors.Count == before && stats.Length == 0) errors.Add(new("this bonus gives nothing: it needs effects", line));
        if (stats.Any(s => AttributeModifiers.IsInput(s.Key))) errors.Add(new("a bonus of an attribute can't raise attributes: they would raise each other without end", line));
        if (errors.Count > before) return null;
        var words = from.Items.TryGetValue("effects", out var effects) && effects.Value is List<TomlValue> list ? list.Select(e => e.Value as string).OfType<string>().ToList() : [];
        shown.AddRange(words.Select(w => $"{per} {attribute.Name} = {Uniques.OneLine(w)}"));
        return new(at, per, stats);
    }
}

/// <summary>Gives the characters of the server what <see cref="Attributes"/> says their attributes give.</summary>
public sealed class ServerAttributes : IDisposable
{
    sealed class Seen { public int Generation; public int[] Counts = []; public object Token = new(); }

    readonly string _owner;
    readonly ConditionalWeakTable<Player, Seen> _seen = new();
    readonly IDisposable _tick;
    IDisposable? _formulas;
    volatile Attributes.More[] _more = [];
    volatile int _generation;
    volatile bool _stopped;
    string _applied = "";

    public ServerAttributes(string owner)
    {
        _owner = owner;
        _tick = GameEvents.AreaTick.Add(owner, GameEvents.Always(Tick));
    }

    public void Apply(IReadOnlyList<Attributes.Changed> changed)
    {
        string now = string.Join('\n', changed.Select(c => $"{string.Join(';', c.Formulas)} {string.Join(';', c.More.Select(m => $"{m.Attribute} {m.Per} {string.Join(',', m.Stats)}"))}"));
        if (now == _applied) return;
        _applied = now;
        _formulas?.Dispose();
        _formulas = null;
        var formulas = changed.SelectMany(c => c.Formulas).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        if (formulas.Count > 0) _formulas = Quantities.SetScoped(_owner, formulas);
        _more = [.. changed.SelectMany(c => c.More)];
        _generation++;
    }

    Task Tick(Player player, double _)
    {
        if (_stopped || player.Closed) return Task.CompletedTask;
        // Before the bonuses: new ones under the old number are only given again.
        int generation = _generation;
        var more = _more;
        if (more.Length == 0 && !_seen.TryGetValue(player, out var _)) return Task.CompletedTask;
        var seen = _seen.GetOrCreateValue(player);
        var pools = player.Pools;
        int[] counts = [.. more.Select(m => Math.Max(0, m.Attribute switch { 0 => pools.Strength, 1 => pools.Dexterity, _ => pools.Intelligence }) / m.Per)];
        if (seen.Generation == generation && seen.Counts.AsSpan().SequenceEqual(counts)) return Task.CompletedTask;
        var sum = new Dictionary<uint, long>();
        for (int i = 0; i < more.Length; i++)
            foreach (var (key, value) in more[i].Stats) sum[key] = sum.GetValueOrDefault(key) + (long)value * counts[i];
        object token = new();
        (seen.Generation, seen.Counts, seen.Token) = (generation, counts, token);
        // The ones given before end with the token; given even when empty, so that the character's stats are built again.
        Game.GainStandingStats(player, [.. sum.Where(s => s.Value != 0).Select(s => (s.Key, (int)Math.Clamp(s.Value, int.MinValue, int.MaxValue)))],
            () => !_stopped && _generation == generation && ReferenceEquals(seen.Token, token));
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _stopped = true;
        _tick.Dispose();
        _formulas?.Dispose();
    }
}
