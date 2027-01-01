using System.Globalization;
using System.Runtime.CompilerServices;
using GameServer.Core;

namespace ItemForge;

/// <summary>
/// The numbers in a keystone's own text. The game has one on/off stat for a keystone: its numbers are words to the client, and part
/// of the server's rules. What the server lets a mod add on top of such a rule is here, for each number that can be reached so.
/// </summary>
public static class Keystones
{
    public enum How
    {
        /// <summary>The difference to the game's number is added to the stat.</summary>
        Add,
        /// <summary>The stat is the number.</summary>
        Set,
        /// <summary>The stat is the number where it isn't higher.</summary>
        AtLeast,
        /// <summary>As Add, while something else gives the stat.</summary>
        AddIfThere,
    }

    /// <param name="Plus">Added to what is added, where the server cuts off a part that is almost whole.</param>
    public readonly record struct Effect(uint Stat, How How = How.Add, int Times = 1, int Plus = 0);

    /// <param name="Line">The line of the keystone's text, from 0, and <paramref name="Number"/> which of its numbers; -1 for a line that is
    /// there (1) or left out (0).</param>
    /// <param name="Stock">The game's number. Another one in the client's text means that the rule has changed.</param>
    /// <param name="Effects">None for a number that goes into a formula (<see cref="Formulas"/>).</param>
    public sealed record Rule(string Keystone, int Line, int Number, decimal Stock, decimal Least, decimal Most, params Effect[] Effects)
    {
        /// <summary>The server's name for the number, which only this mod's core patch gives it.</summary>
        public string? Name { get; init; }
    }

    static Rule Named(string keystone, int line, int number, decimal stock, decimal least, decimal most, string name) =>
        new(keystone, line, number, stock, least, most) { Name = name };

    /// <param name="Values">The numbers that aren't the game's.</param>
    /// <param name="Lines">The lines of the client's text that change, by their place; null for one left out.</param>
    public sealed record Change(string Keystone, IReadOnlyList<(Rule Rule, decimal Value)> Values, IReadOnlyDictionary<int, string?> Lines);

    const string Fire = "keystone_avatar_of_fire", Battery = "keystone_eldritch_battery", Ward = "keystone_wicked_ward", Magebane = "keystone_magebane",
        Solipsism = "keystone_solipsism", Herald = "keystone_herald_of_doom", Palm = "keystone_hollow_palm_technique",
        PalmLeast = "keystone_hollow_palm_minimum_damage", PalmMost = "keystone_hollow_palm_maximum_damage";

    static readonly Rule[] Rules =
    [
        new(Fire, 0, 0, 50, 0, 100, [.. new[] { "physical", "cold", "lightning" }.Select(t => new Effect(Stat.Of($"base_{t}_damage_%_to_convert_to_fire")))]),
        new(Fire, 1, -1, 1, 0, 1, [.. new[] { "physical", "lightning", "cold", "chaos" }.Select(t => new Effect(Stat.Of($"base_deal_no_{t}_damage")))]),
        new("keystone_ancestral_bond", 1, 0, 1, 0, 100, new Effect(Stat.NumberOfAdditionalTotemsAllowed)),
        new("keystone_runebinder", 0, 0, -1, -100, 100, new Effect(Stat.NumberOfAdditionalTotemsAllowed)),
        new("keystone_mana_shield", 0, 0, 40, 0, 100, new Effect(Stat.BaseDamageRemovedFromManaBeforeLifePct)),
        new("keystone_ghost_dance", 1, 1, 3, 0, 100, new Effect(Stat.GhostDanceMaxStacks)),
        new("keystone_ghost_dance", 2, 0, 3, 0, 1000, new Effect(Stat.GhostDanceRestorePctEvasionAsEnergyShieldWhenHit)),
        new("keystone_divine_shield", 1, 0, 3, 3, 100, new Effect(Stat.GainPermilliageTotalPhysDamagePreventedRecentlyAsEsRegenPerSec, Times: 10)),
        new("keystone_minion_instability", 0, 0, 33, 33, 1000, new Effect(Stat.MinionsExplodeOnLowLifeMaximumLifePctToDeal, How.AtLeast)),
        new("keystone_glancing_blows", 2, 0, 65, 0, 100, new Effect(Stat.BaseBlockPctDamageTaken)),
        // The server's cap of 90 comes before its own -10, so the maximum stays 80 or less whatever this is.
        new("keystone_versatile_combatant", 0, 0, -10, -90, 5, new Effect(Stat.MaximumBlockPct)),
        new("keystone_versatile_combatant", 1, 0, -10, -90, 5, new Effect(Stat.BaseMaximumSpellBlockPct)),
        // At 0 a character whose Exposure has an extra part would still inflict that.
        new("keystone_elemental_equilibrium", 1, 0, -25, -200, -1, new Effect(Stat.ElementalEquilibriumEffectPlusPct, Times: -4, Plus: 1)),
        new("keystone_quiet_might", 0, 0, 3, 0, 1000, new Effect(Stat.QuietMightKeystoneSpellDamagePlusPctFinalPerPowerCharge, How.Set)),
        // 0 is the game's number for these.
        new(Herald, 1, 0, 50, 1, 1000, new Effect(Stat.KeystoneHeraldBuffEffectPlusPctFinalOnYou, How.Set)),
        new(Herald, 2, 0, 100, 1, 10_000, new Effect(Stat.KeystoneHeraldHitDamagePlusPctFinal, How.Set)),
        new(Herald, 3, 0, 50, 1, 10_000, new Effect(Stat.KeystoneHeraldDamageOverTimePlusPctFinal, How.Set)),
        new(Herald, 4, 0, 25, 1, 10_000, new Effect(Stat.KeystoneHeraldMinionDamagePlusPctFinal, How.Set)),
        new("keystone_crimson_dance", 0, 0, 8, 8, 100, new Effect(Stat.BleedingStacksUpToXTimes, How.AtLeast)),
        new("keystone_hollow_palm_technique", 1, 0, 40, 0, 1000, new Effect(Stat.HollowPalmTechniqueMeleeSkillAttackSpeedPlusPctFinalFromKeystone, How.AddIfThere)),
        new(Battery, 2, 0, 50, 0, 100),
        new(Ward, 1, 0, 40, 0, 100),
        new(Magebane, 1, 0, 1, 0, 100),
        new(Magebane, 1, 1, 15, 1, 1000),
        new(Solipsism, 1, 0, 2, 0, 100),
        new(Solipsism, 1, 1, 15, 1, 1000),
        // With the core patch.
        Named("keystone_call_to_arms", 1, 0, 100, 0, 1000, "keystone_call_to_arms_more_duration"),
        Named("keystone_acrobatics", 0, 0, 50, 1, 1000, "keystone_acrobatics_suppression_as_dodge_pct"),
        Named("keystone_acrobatics", 1, 0, 75, 1, 100, "keystone_acrobatics_maximum_spell_dodge"),
        Named("keystone_blood_magic", 1, 0, 10, 0, 1000, "keystone_blood_magic_more_life"),
        Named("keystone_pain_attunement", 0, 0, 30, 0, 10000, "keystone_pain_attunement_more_spell_damage"),
        Named("keystone_point_blank", 0, 0, 30, 0, 100, "keystone_point_blank_more_damage"),
        Named("keystone_projectile_evasion", 1, 0, 25, 0, 100, "keystone_arrow_dancing_less_evasion"),
        Named("keystone_elemental_overload", 0, 1, 40, 0, 10000, "keystone_elemental_overload_more_damage"),
        Named("keystone_elemental_overload", 0, 0, 8, 1, 3600, "keystone_elemental_overload_seconds"),
        Named("keystone_crimson_dance", 2, 0, 50, 0, 100, "keystone_crimson_dance_less_bleeding"),
        Named("keystone_eternal_youth", 0, 0, 50, 0, 100, "keystone_eternal_youth_less_regeneration"),
        Named("keystone_eternal_youth", 1, 0, 50, 0, 100, "keystone_eternal_youth_less_leech"),
        Named("keystone_wind_dancer", 0, 0, 20, 0, 100, "keystone_wind_dancer_less_damage"),
        Named("keystone_wind_dancer", 1, 0, 10, 0, 1000, "keystone_wind_dancer_more_evade"),
        Named("keystone_wind_dancer", 2, 0, 20, 0, 1000, "keystone_wind_dancer_more_damage"),
        Named("keystone_miracle_of_thaumaturgy", 1, 0, 20, 0, 100, "keystone_the_agnostic_mana_pct"),
        Named("keystone_supreme_ego", 1, 0, 1, 0, 100, "keystone_supreme_ego_aura_effect"),
        Named("keystone_supreme_ego", 1, 1, 2, 1, 100, "keystone_supreme_ego_reserved_mana_step"),
        Named("keystone_supreme_ego", 2, 0, 40, 0, 1000, "keystone_supreme_ego_more_reservation"),
        Named("keystone_sacred_bastion", 0, 1, 200, 100, 10000, "keystone_imbalanced_guard_armour_pct"),
        Named("keystone_sacred_bastion", 1, 0, 50, 1, 90, "keystone_imbalanced_guard_maximum_reduction"),
        Named("keystone_impale", 1, 0, 5, 0, 100, "keystone_the_impaler_additional_impales"),
        Named("keystone_impale", 2, 0, 5, 1, 60, "keystone_the_impaler_seconds"),
        Named("keystone_hex_master", 1, 0, 20, 0, 100, "keystone_hex_master_less_effect"),
        Named("keystone_lethe_shade", 0, 0, 50, 0, 100, "keystone_lethe_shade_less_damage"),
        Named("keystone_lethe_shade", 1, 0, 100, 0, 1000, "keystone_lethe_shade_more_duration"),
        Named("keystone_precise_technique", 0, 0, 40, 0, 10000, "keystone_precise_technique_more_damage"),
        Named("keystone_fire_purist", 1, 0, 1, 1, 60, "keystone_voracious_flame_seconds"),
        Named("keystone_fire_purist", 2, 0, 25, 0, 100, "keystone_voracious_flame_less_damage"),
        Named("keystone_lightning_purist", 0, 0, 25, 0, 10000, "keystone_roiling_tempest_more_maximum"),
        Named("keystone_lightning_purist", 1, 0, 50, 0, 100, "keystone_roiling_tempest_less_minimum"),
        Named("keystone_disciple_of_kitava", 0, 0, 5, 0, 100, "keystone_disciple_of_kitava_recovery_pct"),
        Named("keystone_disciple_of_kitava", 1, 0, 10, 0, 1000, "keystone_disciple_of_kitava_more_damage_taken"),
        Named("keystone_natures_presence", 0, 0, 2, 0, 10, "keystone_natures_patience_vines_per_second"),
        Named("keystone_natures_presence", 1, 0, 2, 0, 100, "keystone_natures_patience_double_damage"),
        Named("keystone_natures_presence", 2, 0, 1, 0, 10, "keystone_natures_patience_less_damage_taken"),
        Named("keystone_veterans_awareness", 0, 0, 10, 0, 100, "keystone_veterans_awareness_resistances"),
        Named("keystone_veterans_awareness", 1, 0, 20, 0, 100, "keystone_veterans_awareness_physical_reduction"),
        Named("keystone_veterans_awareness", 2, 0, 20, 0, 1000, "keystone_veterans_awareness_more_damage_taken"),
        Named("keystone_hollow_palm_technique", 2, 0, 14, 0, 10000, "keystone_hollow_palm_minimum_damage"),
        Named("keystone_hollow_palm_technique", 2, 1, 20, 0, 10000, "keystone_hollow_palm_maximum_damage"),
        Named("keystone_hollow_palm_technique", 2, 2, 10, 1, 1000, "keystone_hollow_palm_dexterity_step"),
        Named("keystone_versatile_combatant", 2, 0, 2, 0, 100, "keystone_versatile_combatant_spell_block"),
        Named("keystone_ghost_dance", 1, 0, 2, 1, 60, "keystone_ghost_dance_seconds"),
    ];

    /// <summary>Every rule, for the tests.</summary>
    public static IReadOnlyList<Rule> All => Rules;

    /// <summary>The server's formulas with other numbers in them. Each leaves a character without the keystone as it is.</summary>
    public static Dictionary<string, string> Formulas(IReadOnlyList<Change> changes)
    {
        var formulas = new Dictionary<string, string>(StringComparer.Ordinal);
        bool Changed(string keystone) => changes.Any(c => c.Keystone == keystone);
        decimal Now(string keystone, int line, int number) => changes.Where(c => c.Keystone == keystone).SelectMany(c => c.Values)
            .Where(v => v.Rule.Line == line && v.Rule.Number == number).Select(v => (decimal?)v.Value).FirstOrDefault()
            ?? Rules.First(r => r.Keystone == keystone && r.Line == line && r.Number == number).Stock;
        static string N(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
        if (Changed(Battery) || Changed(Ward))
            formulas["energy_shield_recharge_base_per_minute"] = "maximum * 20 * max(0, 1 + rate_increased / 100) * more_factor"
                + $" * (wicked_ward != 0 ? {N(1 - Now(Ward, 1, 0) / 100)} : 1) * (eldritch_battery != 0 ? {N(1 - Now(Battery, 2, 0) / 100)} : 1)";
        if (Changed(Magebane)) formulas["character_suppression_from_dex"] = $"base_chance + floor(dex / {N(Now(Magebane, 1, 1))}) * per_15_dex * {N(Now(Magebane, 1, 0))}";
        if (Changed(Solipsism)) formulas["player_ailment_solipsism_reduction"] = $"floor(max(0, intel) / {N(Now(Solipsism, 1, 1))}) * {N(Now(Solipsism, 1, 0))}";
        foreach (var (rule, value) in changes.SelectMany(c => c.Values))
            if (rule.Name is { } name) formulas[name] = N(value);
        return formulas;
    }

    /// <summary>Reads a list of effects that has lines of a passive's own text, whose numbers no stat holds, with other numbers in them
    /// or not all of them.</summary>
    /// <param name="stat">The stat the text is for, and <paramref name="text"/> all of it.</param>
    /// <param name="own">Gets the lines of the file that have any of this text.</param>
    /// <param name="rest">What of the list isn't this text's.</param>
    /// <param name="change">What changes of it, or null when it is as the game has it.</param>
    /// <returns>Whether any line is the text's own: then the passive keeps the stat.</returns>
    public static bool Read(string stat, string text, List<TomlValue> effects, ISet<int> own, out List<TomlValue> rest, out Change? change)
    {
        (rest, change) = ([], null);
        string[] raw = [.. text.Split('\n').Select(l => l.Trim())];
        var game = raw.Select(ModText.Read).ToArray();
        var written = new (string Text, int Line)?[game.Length];
        foreach (var item in effects)
        {
            if (item.Value is not string words) { rest.Add(item); continue; }
            var others = new List<string>();
            foreach (string line in words.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                var read = ModText.Read(line);
                int at = Array.FindIndex(game, o => One(o.Key) == One(read.Key) && o.Numbers.Count == read.Numbers.Count);
                if (at < 0) { others.Add(line); continue; }
                own.Add(item.Line);
                if (written[at] is not null) throw new ForgeError($"\"{line}\" is in this list twice", item.Line);
                else written[at] = (line, item.Line);
            }
            if (others.Count > 0) rest.Add(new(string.Join("\n", others), item.Line));
        }
        if (written.All(w => w is null)) return false;

        int first = effects[0].Line;
        var values = new List<(Rule, decimal)>();
        var lines = new SortedDictionary<int, string?>();
        for (int i = 0; i < game.Length; i++)
        {
            var rules = Rules.Where(r => r.Keystone == stat && r.Line == i && (r.Number < 0 || r.Number < game[i].Numbers.Count && game[i].Numbers[r.Number].Min == r.Stock)).ToList();
            if (written[i] is not var (line, at))
            {
                // What a line gives is its first number, and others that can be 0: it is gone when they are.
                if (rules.FirstOrDefault() is not { Least: <= 0, Most: >= 0 } gone)
                    throw new ForgeError($"\"{raw[i]}\" is part of this passive's rules on the server and can't be left out while other lines of its own stay", first);
                foreach (var rule in rules.Where(r => r is { Least: <= 0, Most: >= 0 }))
                {
                    Need(rule, first);
                    values.Add((rule, 0));
                }
                lines[i] = null;
                continue;
            }
            var read = ModText.Read(line);
            for (int n = 0; n < game[i].Numbers.Count; n++)
            {
                var (min, max) = read.Numbers[n];
                decimal stock = game[i].Numbers[n].Min;
                if (min != max) throw new ForgeError($"\"{line}\" can't roll: it needs one number, not a range", at);
                if (min == stock) continue;
                if (rules.FirstOrDefault(r => r.Number == n) is not { } rule)
                    throw new ForgeError($"the {Steps.Show(stock)} in \"{raw[i]}\" is fixed in the server's rules, so it can't be changed", at);
                Need(rule, at);
                if (min < rule.Least || min > rule.Most)
                    throw new ForgeError($"the {Steps.Show(stock)} in \"{raw[i]}\" can be from {Steps.Show(rule.Least)} to {Steps.Show(rule.Most)}", at);
                if (min != decimal.Truncate(min)) throw new ForgeError($"the {Steps.Show(stock)} in \"{raw[i]}\" can only be a whole number", at);
                values.Add((rule, min));
                lines[i] = line;
            }
        }
        // "Adds 14 to 20".
        decimal Now(string name) => values.Where(v => v.Item1.Name == name).Select(v => (decimal?)v.Item2).FirstOrDefault() ?? Rules.First(r => r.Name == name).Stock;
        if (stat == Palm && Now(PalmLeast) > Now(PalmMost)) throw new ForgeError($"the damage needs its lower number first: {Steps.Show(Now(PalmLeast))} is more than {Steps.Show(Now(PalmMost))}", first);
        if (values.Count > 0) change = new(stat, values, lines);
        return true;

        // "1 second" and "2 seconds" are the same words.
        static string One(string key) => System.Text.RegularExpressions.Regex.Replace(key, @"\b(second|impale)s\b", "$1", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static void Need(Rule rule, int line)
        {
            if (rule.Name is { } name && !ServerHooks.KeystoneNumbers.Contains(name)) throw new ForgeError($"this number of the keystone {ServerHooks.Missing}", line);
            if (rule.Keystone == Herald && !ServerHooks.HeraldNumbers) throw new ForgeError("this keystone's numbers need a LocalExile newer than 0.9.1-beta", line);
        }
    }

    /// <summary>The client's description file with the changed lines in its English text.</summary>
    public static string Shown(string file, IEnumerable<Change> changes)
    {
        string[] lines = file.Split('\n');
        foreach (var change in changes)
        {
            int head = Array.FindIndex(lines, l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is [_, var stat] && stat == change.Keystone);
            // "1 <stat>", the number of wordings, and the first of them.
            string text = head < 0 || head + 2 >= lines.Length ? "" : lines[head + 2];
            int open = text.IndexOf('"'), close = text.LastIndexOf('"');
            if (close <= open) throw new InvalidDataException($"it has no text for {change.Keystone}");
            var shown = text[(open + 1)..close].Split("\\n").Select((l, i) => change.Lines.TryGetValue(i, out string? now) ? now : l).OfType<string>();
            lines[head + 2] = text[..(open + 1)] + string.Join("\\n", shown) + text[close..];
        }
        return string.Join('\n', lines);
    }
}

/// <summary>Gives the characters of the server the numbers of <see cref="Keystones"/>, wherever they have the keystone from.</summary>
public sealed class ServerKeystones : IDisposable
{
    readonly string _owner;
    readonly ConditionalWeakTable<Player, StrongBox<int>> _seen = new();
    readonly IDisposable _tick;
    IDisposable? _sources, _formulas;
    volatile (uint Keystone, (Keystones.Effect Effect, int By)[] Effects)[] _changes = [];
    volatile int _generation;
    volatile bool _stopped;
    string _applied = "";

    public ServerKeystones(string owner)
    {
        _owner = owner;
        _tick = GameEvents.AreaTick.Add(owner, GameEvents.Always(Tick));
    }

    public void Apply(IReadOnlyList<Keystones.Change> changes)
    {
        string now = string.Join('\n', changes.Select(c => $"{c.Keystone} {string.Join(' ', c.Values.Select(v => $"{v.Rule.Line}.{v.Rule.Number}={v.Value}"))}"));
        if (now == _applied) return;
        _applied = now;
        _formulas?.Dispose();
        _formulas = null;
        if (Keystones.Formulas(changes) is { Count: > 0 } formulas) _formulas = Quantities.SetScoped(_owner, formulas);
        _changes = [.. changes.Select(c => (Stat.Of(c.Keystone), Effects: c.Values.SelectMany(v => v.Rule.Effects.Select(e =>
            (e, (int)(e.How is Keystones.How.Set or Keystones.How.AtLeast ? v.Value : (v.Value - v.Rule.Stock) * e.Times + e.Plus)))).ToArray())).Where(c => c.Effects.Length > 0)];
        // Added again each time: life, block and the like are only worked out anew when the sources of stats themselves change.
        _sources?.Dispose();
        _sources = _changes.Length == 0 ? null : GameEvents.PlayerStatSources.Add(_owner, (_, stats) => With(stats));
        _generation++;
    }

    /// <summary>A character's stats with the changed numbers of the keystones it has.</summary>
    public Dictionary<uint, int> With(Dictionary<uint, int> stats)
    {
        var changes = _changes;
        if (_stopped || changes.Length == 0) return stats;
        Dictionary<uint, int>? result = null;
        foreach (var (keystone, effects) in changes)
        {
            // The server has Avatar of Fire do nothing at times, for one who is dead or between areas: then there is nothing to change either.
            if (stats.GetValueOrDefault(keystone) <= 0 || keystone == Stat.KeystoneAvatarOfFire && stats.GetValueOrDefault(Stat.BaseDealNoChaosDamage) <= 0) continue;
            result ??= new(stats);
            foreach (var (effect, by) in effects)
            {
                int now = result.GetValueOrDefault(effect.Stat);
                if (effect.How == Keystones.How.AddIfThere && now == 0) continue;
                result[effect.Stat] = effect.How switch
                {
                    Keystones.How.Set => by,
                    Keystones.How.AtLeast => Math.Max(now, by),
                    _ => (int)Math.Clamp((long)now + by, int.MinValue, int.MaxValue),
                };
            }
        }
        return result ?? stats;
    }

    /// <summary>A character's stats are built again after a change.</summary>
    Task Tick(Player player, double _)
    {
        if (_stopped || player.Closed) return Task.CompletedTask;
        int generation = _generation;
        if (generation == 0) return Task.CompletedTask;
        var seen = _seen.GetOrCreateValue(player);
        if (seen.Value == generation) return Task.CompletedTask;
        seen.Value = generation;
        Game.GainStandingStats(player, [], () => false);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _stopped = true;
        _sources?.Dispose();
        _tick.Dispose();
        _formulas?.Dispose();
    }
}
