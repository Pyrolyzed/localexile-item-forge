using System.Text;
using GameServer.Core;

namespace ItemForge;

/// <summary>What an edited gem changes in the game's tables: by table, row and column, the new value (long, double, string,
/// long[] or double[]).</summary>
public sealed record ForgedRows(string Key, SortedDictionary<(string Table, int Row), Dictionary<string, object>> Changes);

/// <summary>
/// Writes skill and support gems as TOML and turns edited TOML back into the rows of the game's tables. Every number comes
/// from the client's own tables, for each level by itself; nothing is computed, so an entry says what the game has. What
/// an edit doesn't change is not in its <see cref="ForgedRows"/>.
/// </summary>
public sealed class Gems
{
    const string Levels = "GrantedEffectsPerLevel", Sets = "GrantedEffectStatSets", SetLevels = "GrantedEffectStatSetsPerLevel",
        Effects = "GrantedEffects", Quality = "GrantedEffectQualityStats";

    /// <summary>One number per level: (the table's value * Times + Plus) is what a file shows.</summary>
    sealed record NumberField(string Name, string Table, string Column, decimal Times = 1, decimal Plus = 0, decimal Max = 100_000_000);

    static readonly NumberField[] NumberFields =
    [
        new("level_requirement", SetLevels, "PlayerLevelReq", Max: 100),
        new("mana_reservation", Levels, "ManaReservationFlat"), new("mana_reservation_percent", Levels, "ManaReservationPercent", 0.01m),
        new("life_reservation", Levels, "LifeReservationFlat"), new("life_reservation_percent", Levels, "LifeReservationPercent", 0.01m),
        new("cost_multiplier", Levels, "CostMultiplier"),
        new("cast_time", Effects, "CastTime", 0.001m), new("attack_time", Levels, "AttackTime", 0.001m),
        new("cooldown", Levels, "Cooldown", 0.001m), new("uses", Levels, "StoredUses"),
        new("vaal_souls", Levels, "VaalSouls"), new("vaal_uses", Levels, "VaalStoredUses"),
        new("soul_gain_prevention", Levels, "SoulGainPreventionDuration", 0.001m),
        new("crit_chance", SetLevels, "SpellCritChance", 0.01m),
        new("attack_speed", Levels, "AttackSpeedMultiplier", 1, 100), new("attack_damage", SetLevels, "BaseMultiplier", 0.01m, 100),
        new("added_effectiveness", SetLevels, "DamageEffectiveness", 0.01m, 100),
    ];

    public static readonly string[] Fields =
        ["name", "description", "cost", .. NumberFields.Select(n => n.Name), "effects", "quality_effects", "stats", "quality_stats"];

    /// <summary>What 20% quality gives is shown: the table has thousandths for each 1%.</summary>
    const decimal QualityUnit = 0.02m;

    sealed record Gem(string Key, string Name, string File, int Effect, int Set, bool Support, bool Attack, int Top, int[] LevelRows, int[] SetRows,
        string Wording, string About)
    {
        public (string Table, int Row, string Column, string Text)? Description { get; init; }
        public List<(string Table, int Row, string Column)> NameAt { get; init; } = [];
        public int? QualityRow { get; init; }
    }

    readonly Dictionary<string, Gem> _gems = new(StringComparer.OrdinalIgnoreCase);
    readonly ClientTable _levels = ClientTables.Table(Levels), _setLevels = ClientTables.Table(SetLevels), _sets = ClientTables.Table(Sets),
        _effects = ClientTables.Table(Effects), _quality = ClientTables.Table(Quality);
    readonly string[] _statIds;
    readonly Dictionary<string, int> _statRows = new(StringComparer.Ordinal);
    readonly (string Key, string Format, decimal Divisor)[] _costs;
    readonly Dictionary<string, ModText> _texts = new(StringComparer.Ordinal);
    readonly Func<string, string?> _read;

    public IReadOnlyCollection<string> Keys => _gems.Keys;

    /// <summary>The client's description files that gems use.</summary>
    public static readonly string[] TextFiles =
    [
        "skillpopup_stat_filters", "skill_stat_descriptions", "active_skill_gem_stat_descriptions", "gem_stat_descriptions",
        "minion_spell_skill_stat_descriptions", "debuff_skill_stat_descriptions", "buff_skill_stat_descriptions", "aura_skill_stat_descriptions",
        "curse_skill_stat_descriptions", "minion_attack_skill_stat_descriptions", "brand_skill_stat_descriptions",
        "secondary_debuff_skill_stat_descriptions", "offering_skill_stat_descriptions", "single_minion_spell_skill_stat_descriptions",
        "minion_skill_stat_descriptions", "banner_aura_skill_stat_descriptions", "variable_duration_skill_stat_descriptions",
        "beam_skill_stat_descriptions", "minion_spell_damage_skill_stat_descriptions",
    ];

    /// <param name="read">A client description file's text by its name, or null when it isn't there.</param>
    public Gems(Func<string, string?> read)
    {
        _read = read;
        _statIds = [.. ClientTables.Table("Stats").Select(r => r.Text("Id") ?? "")];
        for (int i = 0; i < _statIds.Length; i++) _statRows.TryAdd(_statIds[i], i);
        _costs = [.. ClientTables.Table("CostTypes").Select(r => (Format: (r.Text("FormatText") ?? "").Trim(), Divisor: (decimal)r.Int("Divisor")))
            .Select(c => (ModText.Read(c.Format.Replace("{0}", "1")).Key, c.Format, Math.Max(1, c.Divisor)))];

        var levelRows = Rows(_levels, "GrantedEffect", "Level");
        var setRows = Rows(_setLevels, "StatSet", "GemLevel");
        var quality = new Dictionary<int, int>();
        foreach (var r in _quality) quality.TryAdd(r.Int("GrantedEffectsKey"), r.Index);
        var bases = ClientTables.Table("BaseItemTypes");
        var variants = ClientTables.Table("GemEffects");
        var skills = ClientTables.Table("ActiveSkills");
        var tagNames = ClientTables.Table("GemTags").Select(r => ModText.Plain(r.TextOrNull("Tag") ?? "")).ToArray();
        int attack = ClientTables.Table("ActiveSkillType").First("Id", "Attack")?.Index ?? -1;
        var tops = ClientTables.Table("ItemExperiencePerLevel").GroupBy(r => r.Int("ItemExperienceType")).ToDictionary(g => g.Key, g => g.Count());
        var wordings = Wordings(read("skillpopup_stat_filters") ?? "");
        var taken = new HashSet<int>();
        var known = variants.Where(v => !v.IsNull("GrantedEffect")).Select(v => v.Int("GrantedEffect")).ToHashSet();
        var seconds = new List<(int Effect, string Name, ClientRow Gem)>();
        foreach (var gem in ClientTables.Table("SkillGems"))
        {
            if (gem.IntOrNull("BaseItemTypesKey") is not { } baseRow) continue;
            string baseName = bases[baseRow].Text("Name") ?? "";
            if (!Named(baseName)) continue;
            int[] list = gem.Ints("GemVariants");
            for (int i = 0; i < list.Length; i++)
            {
                var variant = variants[list[i]];
                // The gems of the Royale mode, which no one can get.
                if ((variant.Text("Id") ?? "").EndsWith("Royale", StringComparison.Ordinal)) continue;
                string name = i == 0 || variant.Text("Name") is not { Length: > 0 } own ? baseName : own;
                if (!Named(name) || variant.IntOrNull("GrantedEffect") is not { } effect) continue;
                if (variant.IntOrNull("GrantedEffect2") is { } second) seconds.Add((second, name, gem));
                if (taken.Add(effect)) Add(effect, name, gem, variant, i == 0 ? ("BaseItemTypes", baseRow, "Name") : ("GemEffects", variant.Index, "Name"));
            }
        }
        // A second skill that is no gem of its own (what Infernal Cry makes corpses do).
        foreach (var (effect, name, gem) in seconds)
            if (!known.Contains(effect) && taken.Add(effect)) Add(effect, name, gem, null, null);

        void Add(int effect, string name, ClientRow gem, ClientRow? variant, (string, int, string)? nameAt)
        {
            var row = _effects[effect];
            if (row.IntOrNull("StatSet1") is not { } set || !levelRows.TryGetValue(effect, out var levels) || !setRows.TryGetValue(set, out var setLevels)) return;
            bool support = row.Bool("IsSupport"), gaps = !Straight(_levels, levels, "Level") || !Straight(_setLevels, setLevels, "GemLevel");
            var skill = row.IntOrNull("ActiveSkill") is { } s ? skills[s] : (ClientRow?)null;
            string key = Uniques.Snake(name) + (variant is null ? "_second" : ""), unused = key;
            for (int n = 2; _gems.ContainsKey(unused); n++) unused = key + "_" + n;
            (string, int, string, string)? description = support
                ? variant is { } v && v.Text("SupportText") is { Length: > 0 } about ? ("GemEffects", v.Index, "SupportText", Lf(about)) : null
                : skill is { } sk && sk.Text("Description") is { Length: > 0 } words ? ("ActiveSkills", sk.Index, "Description", Lf(words)) : null;
            var names = new List<(string, int, string)>();
            if (nameAt is { } item) names.Add(item);
            if (variant is not null && skill is { } named && named.Text("DisplayedName") == name) names.Add(("ActiveSkills", named.Index, "DisplayedName"));
            string attributes = string.Join(", ", new[] { ("Strength", "StrengthRequirementPercent"), ("Dexterity", "DexterityRequirementPercent"),
                ("Intelligence", "IntelligenceRequirementPercent") }.Where(a => gem.Int(a.Item2) > 0).Select(a => $"{a.Item1} {gem.Int(a.Item2)}%"));
            string tags = variant is null ? "" : string.Join(", ", variant.Value.Ints("GemTags").Select(t => tagNames[t]).Where(t => t.Length > 0));
            int top = gaps ? 0 : Math.Min(gem.IntOrNull("ItemExperienceType") is { } type && tops.TryGetValue(type, out int count) ? count : levels.Length,
                Math.Min(levels.Length, setLevels.Length));
            string colour = gem.Int("GemColour") switch { 1 => "strength", 2 => "dexterity", 3 => "intelligence", _ => "other" };
            var info = new StringBuilder();
            if (variant is null) info.Append($"# What {name} does besides its own entry.\n");
            if (tags.Length > 0) info.Append($"# Tags: {tags}\n");
            if (attributes.Length > 0) info.Append($"# Attributes: {attributes}\n");
            info.Append(gaps ? $"# The game only has numbers for the levels {string.Join(", ", setLevels.Select(r => _setLevels[r].Int("GemLevel")))}; lists have one for each.\n"
                : $"# Levels: {top}" + (setLevels.Length > top ? $", {setLevels.Length} with modifiers that raise them" : "") + "\n");
            if (row.Ints("StatSet2").Length > 0) info.Append("# Other parts of this skill keep the game's values.\n");
            _gems[unused] = new(unused, name, (support ? "supports_" : gem.Bool("IsVaalVariant") ? "vaal_" : "skills_") + colour, effect, set, support,
                skill is { } a && a.Ints("ActiveSkillTypes").Contains(attack), top, levels, setLevels,
                support ? "gem_stat_descriptions" : wordings.GetValueOrDefault(skill?.Text("Id") ?? "", "skill_stat_descriptions"), info.ToString())
            {
                Description = description, NameAt = names, QualityRow = quality.TryGetValue(effect, out int q) ? q : null,
            };
        }

        static bool Named(string name) => !name.StartsWith('[') && name.Any(char.IsLetter);
        static Dictionary<int, int[]> Rows(ClientTable table, string key, string level) => table.Where(r => !r.IsNull(key)).GroupBy(r => r.Int(key))
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Int(level)).Select(r => r.Index).ToArray());
        static bool Straight(ClientTable table, int[] rows, string level) => rows.Select((r, i) => table[r].Int(level) == i + 1).All(x => x);
    }

    static string Lf(string text) => text.Replace("\r", "").Trim();

    /// <summary>Which description file words each skill, from the client's list of what a skill's tooltip shows.</summary>
    static Dictionary<string, string> Wordings(string filters)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string raw in filters.Split('\n'))
        {
            string line = raw.TrimEnd('\r', ' ');
            if (line.Length == 0 || line[0] is '\t' or '{' or '}') continue;
            if (line.StartsWith("copy ", StringComparison.Ordinal))
            {
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 3 && result.TryGetValue(parts[2], out string? same)) result[parts[1]] = same;
            }
            else if (line.IndexOf('"') is > 0 and var quote) result[line[..quote].Trim()] = Path.GetFileNameWithoutExtension(line[(quote + 1)..].TrimEnd('"'));
        }
        return result;
    }

    ModText Wording(string file)
    {
        if (!_texts.TryGetValue(file, out var text))
            _texts[file] = text = ModText.OfClient(file, _read, ClientTables.Table("stat_descriptions").SelectMany(r => (r.Text("block") ?? "").Split('\n')));
        return text;
    }

    // ---- The game's values ----

    /// <summary>Every stat of a gem with its value at each level, as the game adds them up.</summary>
    List<(string Stat, decimal[] Values)> StatsOf(Gem gem)
    {
        var order = new List<int>();
        var values = new Dictionary<int, decimal[]>();
        var resolved = new HashSet<int>();
        int count = gem.SetRows.Length;
        decimal[] Of(int stat)
        {
            if (values.TryGetValue(stat, out var v)) return v;
            order.Add(stat);
            return values[stat] = new decimal[count];
        }
        var set = _sets[gem.Set];
        foreach (int s in set.Ints("ImplicitStats")) Array.Fill(Of(s), 1);
        foreach (var (s, v) in set.Ints("ConstantStats").Zip(set.Ints("ConstantStatsValues"))) { Array.Fill(Of(s), v); resolved.Add(s); }
        for (int l = 0; l < count; l++)
        {
            var row = _setLevels[gem.SetRows[l]];
            var seen = new HashSet<int>(resolved);
            foreach (var (s, v) in row.Ints("FloatStats").Zip(row.Ints("BaseResolvedValues")).Concat(row.Ints("AdditionalStats").Zip(row.Ints("AdditionalStatsValues"))))
            {
                var of = Of(s);
                of[l] = (seen.Add(s) ? 0 : of[l]) + v;
            }
        }
        return [.. order.Select(s => (_statIds[s], values[s]))];
    }

    /// <summary>A gem's stats as the tables have them, for the tests: its effect, its levels and the row of a stat.</summary>
    public (int Effect, int[] GemLevels, int Levels, List<(string Stat, decimal[] Values)> Stats, Func<string, int> Row) StatsAt(string key) => _gems[key] is var gem
        ? (gem.Effect, [.. gem.SetRows.Select(r => _setLevels[r].Int("GemLevel"))], gem.LevelRows.Length, StatsOf(gem), s => _statRows[s]) : default;

    public int TopOf(string key) => _gems[key].Top;

    List<(string Stat, decimal[] Values)> QualityOf(Gem gem)
    {
        if (gem.QualityRow is not { } at) return [];
        var row = _quality[at];
        return [.. row.Ints("StatsKeys").Zip(row.Ints("StatsValuesPermille")).GroupBy(p => p.First)
            .Select(g => (_statIds[g.Key], new[] { g.Sum(p => p.Second) * QualityUnit }))];
    }

    (ClientTable Table, int[] Rows, string Column) Cells(Gem gem, NumberField field) => field.Table switch
    {
        Effects => (_effects, [gem.Effect], field.Column),
        Levels => (_levels, gem.LevelRows, field.Column),
        // An attack that doesn't use the weapon (Shield Crush) has a chance of its own in another column.
        _ => (_setLevels, gem.SetRows, field.Name == "crit_chance" && (gem.SetRows.Any(r => _setLevels[r].Int("AttackCritChance") != 0)
            || (gem.Attack && gem.SetRows.All(r => _setLevels[r].Int("SpellCritChance") == 0))) ? "AttackCritChance" : field.Column),
    };

    static decimal[] Raw((ClientTable Table, int[] Rows, string Column) cells) =>
        [.. cells.Rows.Select(r => (decimal)(cells.Table[r].LongOrNull(cells.Column) ?? 0))];

    static bool Untold(NumberField field, Gem gem, decimal[] raw) => field.Name switch
    {
        "cost_multiplier" => !gem.Support && raw.All(v => v == 100),
        "cast_time" => gem.Support || raw[0] == 0,
        "level_requirement" => false,
        _ => raw.All(v => v == 0),
    };

    /// <summary>The cost of each type at each level.</summary>
    SortedDictionary<int, decimal[]> CostsOf(Gem gem)
    {
        var result = new SortedDictionary<int, decimal[]>();
        for (int l = 0; l < gem.LevelRows.Length; l++)
        {
            var row = _levels[gem.LevelRows[l]];
            foreach (var (type, amount) in row.Ints("CostTypes").Zip(row.Ints("CostAmounts")))
            {
                if (!result.TryGetValue(type, out var all)) result[type] = all = new decimal[gem.LevelRows.Length];
                all[l] += amount;
            }
        }
        return result;
    }

    // ---- Writing ----

    /// <summary>The reference files: name and text.</summary>
    public Dictionary<string, string> Write()
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in _gems.Values.GroupBy(g => g.File))
        {
            var text = new StringBuilder("# Written by Item Forge: changes here are lost. To change a gem, copy its [header] and the lines to\n"
                + "# change into a .toml file in the edits folder. Lines left out stay as the game has them.\n"
                + "# \"(1-20)\" goes up evenly from the first level to the last one a gem has by itself, and on above it. Where the\n"
                + "# game has uneven steps, # stands for a number and values has it for each level. quality_effects is for 20% quality.\n");
            foreach (var gem in group.OrderBy(g => g.Key, StringComparer.Ordinal)) text.Append('\n').Append(Write(gem));
            files[group.Key + ".toml"] = text.ToString();
        }
        return files;
    }

    string Write(Gem gem)
    {
        var text = new StringBuilder($"[gems.{gem.Key}]\n").Append(gem.About);
        if (gem.NameAt.Count > 0) text.Append($"name = {TomlReader.Quote(gem.Name)}\n");
        if (gem.Description is { } about) text.Append($"description = {TomlReader.Quote(about.Text)}\n");
        var costs = CostsOf(gem);
        if (costs.Count == 1) text.Append($"cost = {Cost(costs.First())}\n");
        else if (costs.Count > 1) text.Append($"cost = [{string.Join(", ", costs.Select(Cost))}]\n");
        foreach (var field in NumberFields)
        {
            decimal[] raw = Raw(Cells(gem, field));
            if (Untold(field, gem, raw)) continue;
            text.Append($"{field.Name} = {Value([.. raw.Select(v => v * field.Times + field.Plus)], raw, v => (v - field.Plus) / field.Times)}\n");
        }
        Lines("effects", "stats", StatsOf(gem), gem.Top, 1);
        Lines("quality_effects", "quality_stats", QualityOf(gem), 1, QualityUnit);
        return text.ToString();

        string Value(decimal[] shown, decimal[] raw, Func<decimal, decimal> back) => Shortest(shown, raw, back) is { } few
            ? few.From == few.To ? Steps.Show(few.From) : $"\"({Steps.Show(few.From)}-{Steps.Show(few.To)})\"" : Steps.List(shown);

        (decimal From, decimal To)? Shortest(decimal[] shown, decimal[] raw, Func<decimal, decimal> back) =>
            Steps.Short(shown, gem.Top, s => s.At.Select(v => Math.Round(back(v), MidpointRounding.AwayFromZero)).SequenceEqual(raw));

        string Cost(KeyValuePair<int, decimal[]> cost)
        {
            var (_, format, divisor) = _costs[cost.Key];
            decimal[] shown = [.. cost.Value.Select(v => v / divisor)];
            return Shortest(shown, cost.Value, v => v * divisor) is { } few
                ? TomlReader.Quote(format.Replace("{0}", few.From == few.To ? Steps.Show(few.From) : $"({Steps.Show(few.From)}-{Steps.Show(few.To)})"))
                : $"{{ text = {TomlReader.Quote(format.Replace("{0}", "#"))}, values = {Steps.List(shown)} }}";
        }

        void Lines(string shownAs, string restAs, List<(string Stat, decimal[] Values)> stats, int top, decimal unit)
        {
            var (lines, rest) = Wording(gem.Wording).WordLevels([.. stats.Where(s => s.Values.Any(v => v != 0))], top, unit);
            if (lines.Count > 0) text.Append($"{shownAs} = [\n{string.Concat(lines.Select(l => $"\t{l.Toml},\n"))}]\n");
            if (rest.Count == 0) return;
            text.Append($"{restAs} = {{\n");
            foreach (string stat in rest)
            {
                decimal[] values = stats.First(s => s.Stat == stat).Values;
                text.Append($"\t{TomlReader.Quote(stat)} = {Value(values, [.. values.Select(v => v / unit)], v => v / unit)},\n");
            }
            text.Append("}\n");
        }
    }

    // ---- Reading ----

    public ForgedRows? Read(string key, TomlTable entry, int line, List<ForgeError> errors)
    {
        if (!_gems.TryGetValue(key, out var gem))
        {
            errors.Add(new($"there is no gem \"{key}\"{Uniques.Near(key, _gems.Keys)}", line));
            return null;
        }
        int before = errors.Count;
        foreach (var (name, value) in entry.Items)
            if (!Fields.Contains(name, StringComparer.OrdinalIgnoreCase)) errors.Add(new($"\"{name}\" {Unknown(name)}", value.Line));
        var made = new ForgedRows(gem.Key, []);
        void Put(string table, int row, string column, object value)
        {
            if (!made.Changes.TryGetValue((table, row), out var cells)) made.Changes[(table, row)] = cells = new(StringComparer.Ordinal);
            cells[column] = value;
        }
        void Field(string name, Action<TomlValue> read)
        {
            if (!entry.Items.TryGetValue(name, out var value)) return;
            try { read(value); } catch (ForgeError e) { errors.Add(e); }
        }

        Field("name", v =>
        {
            string name = Uniques.Text(v, "name").Trim();
            if (name.Length == 0) throw new ForgeError("name is empty", v.Line);
            if (gem.NameAt.Count == 0) throw new ForgeError("this part of a gem has no name to change", v.Line);
            if (name != gem.Name) foreach (var (table, row, column) in gem.NameAt) Put(table, row, column, name);
        });
        Field("description", v =>
        {
            string words = Lf(Uniques.Text(v, "description"));
            if (gem.Description is not { } about) throw new ForgeError("this gem has no description in the game to change", v.Line);
            if (words != about.Text) Put(about.Table, about.Row, about.Column, words);
        });
        Field("cost", v =>
        {
            var wanted = new SortedDictionary<int, decimal[]>();
            bool free = v.Value is string none && none.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);
            foreach (var one in free ? [] : v.Value as List<TomlValue> ?? [v])
            {
                var (text, values) = Line(one, "cost", gem.LevelRows.Length, gem.Top);
                if (ModText.NumbersOf(text, values, gem.Top, gem.LevelRows.Length, out string costKey) is not { } numbers)
                    throw new ForgeError($"\"{text}\" needs a list of values for each #", one.Line);
                var known = _costs.Select((c, i) => (c.Key, c.Format, Type: i)).Where(c => !c.Format.StartsWith("[DNT]", StringComparison.Ordinal)).ToList();
                if (known.FirstOrDefault(c => c.Key == costKey) is not { Key: not null } found || numbers.Count != 1)
                    throw new ForgeError($"a cost reads {string.Join(", ", known.Select(c => $"\"{c.Format.Replace("{0}", "5")}\""))}, not \"{text}\"", one.Line);
                if (!wanted.TryAdd(found.Type, [.. numbers[0].At.Select((n, i) => n >= 0 ? ToTable(n * _costs[found.Type].Divisor, numbers[0].Exact[i], i + 1, "cost", one.Line)
                        : throw new ForgeError("a cost can't be below 0", one.Line))]))
                    throw new ForgeError($"the cost \"{text}\" is given twice", one.Line);
            }
            for (int l = 0; l < gem.LevelRows.Length; l++)
            {
                var old = _levels[gem.LevelRows[l]];
                int[] had = old.Ints("CostTypes");
                // A type the level has already keeps its place, also with 0.
                int[] types = [.. had.Where(wanted.ContainsKey).Concat(wanted.Keys.Where(t => wanted[t][l] != 0)).Distinct()];
                long[] amounts = [.. types.Select(t => (long)wanted[t][l])];
                if (types.SequenceEqual(had) && amounts.SequenceEqual(Longs(old, "CostAmounts"))) continue;
                Put(Levels, old.Index, "CostTypes", types.Select(t => (long)t).ToArray());
                Put(Levels, old.Index, "CostAmounts", amounts);
            }
        });

        decimal[]? requirement = null;
        foreach (var field in NumberFields)
            Field(field.Name, v =>
            {
                var cells = Cells(gem, field);
                decimal[] raw = Raw(cells);
                var steps = Steps.Read(v, field.Name, field.Table == Effects ? 1 : gem.Top, raw.Length);
                // Steps that go on above the last level written stop at what the game can have.
                decimal[] wanted = [.. steps.At.Select((n, i) => steps.Exact[i] ? n : Math.Clamp(n, 0, field.Max)).Select((n, i) => n < 0 || n > field.Max
                    ? throw new ForgeError($"{field.Name} is from 0 to {Steps.Show(field.Max)}, not {Steps.Show(n)}", v.Line)
                    : ToTable((n - field.Plus) / field.Times, steps.Exact[i], i + 1, field.Name, v.Line))];
                if (wanted.SequenceEqual(raw)) return;
                bool level = field.Name == "level_requirement";
                if (level) requirement = wanted;
                for (int i = 0; i < raw.Length; i++)
                {
                    if (wanted[i] == raw[i]) continue;
                    Put(field.Table, cells.Rows[i], cells.Column, level ? (double)wanted[i] : (object)(long)wanted[i]);
                    if (level && gem.LevelRows.FirstOrDefault(r => _levels[r].Int("Level") == _setLevels[cells.Rows[i]].Int("GemLevel"), -1) is >= 0 and var other)
                        Put(Levels, other, "PlayerLevelReq", (double)wanted[i]);
                    // The game only counts a cooldown of a skill that has uses.
                    if (field.Name == "cooldown" && wanted[i] > 0 && !entry.Items.ContainsKey("uses") && _levels[cells.Rows[i]].Int("StoredUses") == 0)
                        Put(Levels, cells.Rows[i], "StoredUses", 1L);
                }
            });

        var stats = StatsOf(gem);
        var target = Words("effects", "stats", stats, gem.SetRows.Length, gem.Top, 1);
        var qualities = QualityOf(gem);
        var qualityTarget = Words("quality_effects", "quality_stats", qualities, 1, 1, QualityUnit);
        if (errors.Count > before) return null;

        PutStats(gem, stats, target, requirement, Put);
        if (qualityTarget.Any(q => q.Value[0] != (qualities.FirstOrDefault(s => s.Stat == q.Key).Values?[0] ?? 0)))
        {
            if (gem.QualityRow is not { } at)
            {
                errors.Add(new("quality does nothing for this gem in the game, so quality effects can't be added", line));
                return null;
            }
            var kept = qualityTarget.Where(q => q.Value[0] != 0).ToList();
            Put(Quality, at, "StatsKeys", kept.Select(q => (long)_statRows[q.Key]).ToArray());
            Put(Quality, at, "StatsValuesPermille", kept.Select(q => (long)Math.Round(q.Value[0] / QualityUnit)).ToArray());
        }
        return made;

        Dictionary<string, decimal[]> Words(string shownAs, string restAs, List<(string Stat, decimal[] Values)> stock, int levels, int top, decimal unit) =>
            StatReader.Read(Wording(gem.Wording), stock, levels, top, unit, _statRows, shownAs, restAs, Field, errors);
    }

    internal static decimal ToTable(decimal value, bool exact, int level, string name, int line)
    {
        decimal whole = Math.Round(value, MidpointRounding.AwayFromZero);
        // A cost per second is kept per minute, so it may not end.
        if (exact && Math.Abs(whole - value) > 0.001m) throw new ForgeError($"{name}: the number at level {level} has more decimals than the game keeps", line);
        return Math.Abs(whole) <= int.MaxValue ? whole : throw new ForgeError($"{name}: the number at level {level} is too large", line);
    }

    /// <summary>An effect or cost: its text, or { text = "... # ...", values = [ ... ] } with a list for each #.</summary>
    internal static (string Text, List<Steps> Values) Line(TomlValue item, string name, int levels, int top)
    {
        if (item.Value is string words && words.Trim().Length > 0) return (words.Replace("\r", "").Trim(), []);
        if (item.Value is not TomlTable table || !table.Items.TryGetValue("text", out var text) || !table.Items.TryGetValue("values", out var values) || table.Items.Count > 2)
            throw new ForgeError($"an entry of {name} is the text in quotes, or {{ text = \"... # ...\", values = [ ... ] }}", item.Line);
        string line = Uniques.Text(text, "text").Replace("\r", "").Trim();
        // The list of a single # may stand without a list around it.
        if (line.Count(c => c == '#') == 1 && values.Value is not List<TomlValue> { Count: 1 }) return (line, [Steps.Read(values, "values", top, levels)]);
        if (values.Value is not List<TomlValue> list) throw new ForgeError("values needs a list with the numbers of each #: [ [1, 2, 3], [2, 4, 6] ]", values.Line);
        return (line, [.. list.Select(v => Steps.Read(v, "values", top, levels))]);
    }

    // ---- The rows of a changed gem ----

    /// <summary>How much a skill's scaled stats grow with the level a gem requires: such a stat is this times its own factor
    /// (times 1000/60 for one that counts per minute).</summary>
    static double Scale(ClientRow set, double level) =>
        (3.885209 + 0.360246 * (level - 1)) * set.Real("BaseEffectiveness") * Math.Pow(1 + set.Real("IncrementalEffectiveness"), level - 1);

    static long[] Longs(ClientRow row, string column) => [.. row.Ints(column).Select(x => (long)x)];

    void PutStats(Gem gem, List<(string Stat, decimal[] Values)> stock, Dictionary<string, decimal[]> target, decimal[]? requirement,
        Action<string, int, string, object> put)
    {
        var set = _sets[gem.Set];
        int count = gem.SetRows.Length;
        List<long> implicits = [.. Longs(set, "ImplicitStats")], constants = [.. Longs(set, "ConstantStats")], constantValues = [.. Longs(set, "ConstantStatsValues")];
        var rows = gem.SetRows.Select(r => _setLevels[r]).Select(r => (Row: r, Scaled: r.Ints("FloatStats"), Resolved: Longs(r, "BaseResolvedValues"),
            Factors: r.Reals("FloatStatsValues").ToArray(), Stats: Longs(r, "AdditionalStats").ToList(), Values: Longs(r, "AdditionalStatsValues").ToList(),
            Kinds: Longs(r, "StatInterpolations").ToList())).ToArray();

        foreach (var (name, wanted) in target)
        {
            decimal[] now = stock.FirstOrDefault(s => s.Stat == name).Values ?? new decimal[count];
            if (wanted.SequenceEqual(now)) continue;
            int stat = _statRows[name];
            long[] more = [.. wanted.Zip(now, (w, n) => (long)(w - n))];
            bool flag = implicits.Contains(stat);
            var loose = new List<int>();
            for (int l = 0; l < count; l++)
            {
                var row = rows[l];
                int extra = row.Stats.LastIndexOf(stat), scaled = Array.IndexOf(row.Scaled, stat);
                if (extra >= 0) row.Values[extra] += more[l];
                // A skill without a scale can't have more of a scaled stat.
                else if (scaled < 0 || Scale(set, row.Row.Int("PlayerLevelReq")) == 0) loose.Add(l);
                else if (more[l] != 0)
                {
                    long value = row.Resolved[scaled] + more[l];
                    double per = Scale(set, row.Row.Int("PlayerLevelReq")), old = row.Factors[scaled] * per;
                    bool perMinute = old != 0 && row.Resolved[scaled] != 0 ? Math.Abs(row.Resolved[scaled] / old) > 4 : name.Contains("per_minute", StringComparison.Ordinal);
                    // A hair over the number, so rounding and cutting off both give it.
                    row.Factors[scaled] = value == 0 ? 0 : (float)((value + Math.Sign(value) * 0.1) / (per * (perMinute ? 1000 / 60.0 : 1)));
                    row.Resolved[scaled] = value;
                }
            }
            if (loose.Count == 0) continue;
            if (flag)
            {
                // "On" has no number: it goes, and what is wanted comes as any other stat.
                implicits.Remove(stat);
                foreach (int l in loose) more[l] = (long)wanted[l];
            }
            int at = constants.IndexOf(stat);
            bool even = loose.Count == count && more.All(m => m == more[0]);
            if (even && at >= 0)
            {
                constantValues[at] += more[0];
                if (constantValues[at] == 0) { constants.RemoveAt(at); constantValues.RemoveAt(at); }
            }
            else if (even && more[0] != 0) { constants.Add(stat); constantValues.Add(more[0]); }
            else
                foreach (int l in loose.Where(l => more[l] != 0))
                {
                    rows[l].Stats.Add(stat);
                    rows[l].Values.Add(more[l]);
                    rows[l].Kinds.Add(1);
                }
        }

        void PutChanged(string table, ClientRow row, string column, IEnumerable<long> values)
        {
            long[] all = [.. values];
            if (!all.SequenceEqual(Longs(row, column))) put(table, row.Index, column, all);
        }
        PutChanged(Sets, set, "ImplicitStats", implicits);
        PutChanged(Sets, set, "ConstantStats", constants);
        PutChanged(Sets, set, "ConstantStatsValues", constantValues);
        for (int l = 0; l < count; l++)
        {
            var (row, _, resolved, factors, stats, values, kinds) = rows[l];
            // The scaled stats follow the level the gem requires: their own factors take that back.
            if (requirement is not null && requirement[l] != row.Int("PlayerLevelReq")
                && Scale(set, row.Int("PlayerLevelReq")) / Scale(set, (double)requirement[l]) is var by && double.IsFinite(by))
                for (int i = 0; i < factors.Length; i++) factors[i] = (float)(factors[i] * by);
            if (!factors.SequenceEqual(row.Reals("FloatStatsValues"))) put(SetLevels, row.Index, "FloatStatsValues", factors);
            PutChanged(SetLevels, row, "BaseResolvedValues", resolved);
            PutChanged(SetLevels, row, "AdditionalStats", stats);
            PutChanged(SetLevels, row, "AdditionalStatsValues", values);
            PutChanged(SetLevels, row, "StatInterpolations", kinds);
        }
    }

    static string Unknown(string name) => name.ToLowerInvariant() switch
    {
        "tags" => "can't change: the server's rules for gems read them from many places",
        "str_requirement" or "dex_requirement" or "int_requirement" => "can't change: the game takes attributes from level_requirement and the gem's own share of each",
        "item_art" => "can't change for gems yet",
        _ => "is not something a gem has" + Uniques.Near(name, Fields),
    };
}
