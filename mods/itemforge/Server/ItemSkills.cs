using System.Text;
using System.Text.RegularExpressions;
using GameServer.Core;

namespace ItemForge;

/// <summary>The skills only items give (Starfall, Penance Mark, the aspects, the enchantments on gloves...). The game keeps them in
/// the tables gems are in, so they are read and written as gems, without what only a gem item has.</summary>
public sealed partial class Gems
{
    /// <summary>Their section and reference folder.</summary>
    public const string ItemSkills = "item_skills";

    /// <param name="Id">The skill's id in the game.</param>
    /// <param name="Levels">The levels items give it at.</param>
    /// <param name="NamedBy">The entry its name, description and types belong to, when it shares them.</param>
    sealed record Carried(string Id, int[] Levels, string? NamedBy);

    /// <summary>Skills an item gives through a stat instead of naming their level.</summary>
    static readonly string[] ByStat = ["Focus"];

    /// <summary>The generation type of enchantments.</summary>
    const int Enchantment = 10;

    readonly Dictionary<string, Gem> _itemSkills = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _itemSkillIds = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> ItemSkillKeys => _itemSkills.Keys;

    /// <param name="on">The uniques each modifier is on.</param>
    /// <param name="gems">The skills of gems.</param>
    void AddItemSkills(IEnumerable<(string Mod, string On)> on, HashSet<int> gems, Dictionary<int, int[]> levelRows, Dictionary<int, int[]> setRows,
        Dictionary<string, string> wordings, HashSet<int> weaponShots)
    {
        var uniques = on.ToLookup(m => m.Mod, m => m.On, StringComparer.OrdinalIgnoreCase);
        var from = new SortedDictionary<int, List<(string Mod, int Kind, int Level)>>();
        foreach (var mod in ClientTables.Table("Mods"))
        {
            if (!Modifiers.IsItemDomain(mod.Int("Domain")) || mod.Text("Id") is not { } id) continue;
            foreach (int row in mod.Ints("GrantedEffectsPerLevelKeys").Concat(mod.Ints("GrantedEffectRuthless")).Distinct())
                if (row >= 0 && row < _levels.Count && _levels[row].IntOrNull("GrantedEffect") is { } effect && !gems.Contains(effect) && !_effects[effect].Bool("IsSupport"))
                {
                    if (!from.TryGetValue(effect, out var mods)) from[effect] = mods = [];
                    mods.Add((id, mod.Int("GenerationType"), _levels[row].Int("Level")));
                }
        }
        foreach (string id in ByStat)
            if (_effects.First("Id", id) is { } row && !gems.Contains(row.Index) && !from.ContainsKey(row.Index)) from[row.Index] = [];

        // The skill's own row has its name, description and types: some share it with a gem or with each other.
        var named = _gems.Values.Where(g => g.SkillRow is not null).GroupBy(g => g.SkillRow!.Value).ToDictionary(g => g.Key, g => $"[gems.{g.First().Key}]");
        foreach (var (effect, mods) in from)
        {
            var row = _effects[effect];
            if (row.IntOrNull("StatSet1") is not { } set || !levelRows.TryGetValue(effect, out var levels) || !setRows.TryGetValue(set, out var setLevels)
                || row.IntOrNull("ActiveSkill") is not { } at || row.Text("Id") is not { Length: > 0 } id) continue;
            var skill = _skills[at];
            string shown = (skill.Text("DisplayedName") ?? "").Replace("[DNT]", "").Trim(), name = shown.Any(char.IsLetter) ? shown : Regex.Replace(id, "(?<=[a-z0-9])(?=[A-Z])", " ");
            string key = Uniques.Snake(name), unused = key;
            for (int n = 2; _itemSkills.ContainsKey(unused); n++) unused = key + "_" + n;
            bool gaps = !Straight(_levels, levels, "Level") || !Straight(_setLevels, setLevels, "GemLevel");
            int top = gaps ? 0 : Math.Min(levels.Length, setLevels.Length);
            int[] given = [.. mods.Select(m => m.Level).Distinct().Order()];
            string? namedBy = named.GetValueOrDefault(at);
            named.TryAdd(at, $"[{ItemSkills}.{unused}]");

            string[] items = [.. mods.SelectMany(m => uniques[m.Mod]).Distinct().Order(StringComparer.Ordinal)], ids = [.. mods.Select(m => m.Mod).Distinct()];
            var info = new StringBuilder($"# Id: {id}\n");
            if (items.Length > 0) info.Append($"# On: {Some(items)}\n");
            else if (ids.Length > 0) info.Append($"# From the modifier{(ids.Length > 1 ? "s" : "")} {Some(ids)}\n");
            if (setLevels.Length > 1)
                info.Append(gaps ? $"# The game only has numbers for the levels {string.Join(", ", setLevels.Select(r => _setLevels[r].Int("GemLevel")))}; lists have one for each.\n" : $"# Levels: {top}\n");
            if (given.Length > 0) info.Append($"# Items give it at level {string.Join(", ", given)}.\n");
            if (namedBy is not null) info.Append($"# Its name, description and skill_types are those of {namedBy}.\n");
            if (row.Ints("StatSet2").Length > 0) info.Append("# Other parts of this skill keep the game's values.\n");
            _itemSkillIds.TryAdd(id, unused);
            _itemSkills[unused] = new(unused, name, mods.Count > 0 && mods.All(m => m.Kind == Enchantment) ? "enchantments" : items.Length > 0 ? "uniques" : "other", effect, set, false,
                skill.Ints("ActiveSkillTypes").Contains(Array.IndexOf(_types, "Attack")), top, levels, setLevels,
                wordings.GetValueOrDefault(skill.Text("Id") ?? "", "skill_stat_descriptions"), info.ToString())
            {
                Item = new(id, given, namedBy), WeaponShot = weaponShots.Contains(at), SkillRow = at,
                Description = namedBy is null && skill.Text("Description") is { Length: > 0 } words ? (Skills, at, "Description", Lf(words)) : null,
                NameAt = namedBy is null && shown == skill.Text("DisplayedName") && shown.Length > 0 ? [(Skills, at, "DisplayedName")] : [],
            };
        }

        static string Some(string[] all) => string.Join(", ", all.Take(6)) + (all.Length > 6 ? $" and {all.Length - 6} more" : "");
    }

    /// <summary>The reference files of the skills only items give.</summary>
    public Dictionary<string, string> WriteItemSkills() => Files(_itemSkills.Values, "a skill", "\"(1-20)\" goes up evenly from the first level to the last. Where the game has\n"
        + "# uneven steps, # stands for a number and values has it for each level. Items only use the levels named with each skill.\n");

    public ForgedRows? ReadItemSkill(string key, TomlTable entry, int line, List<ForgeError> errors)
    {
        if (_itemSkills.TryGetValue(key, out var skill) || (_itemSkillIds.TryGetValue(key, out string? own) && _itemSkills.TryGetValue(own, out skill))) return Read(skill, entry, line, errors);
        errors.Add(new($"there is no skill \"{key}\" that only items give" + (_gems.TryGetValue(key, out var gem) ? $": it is a gem's, [gems.{gem.Key}]" : Uniques.Near(key, _itemSkills.Keys)), line));
        return null;
    }
}
