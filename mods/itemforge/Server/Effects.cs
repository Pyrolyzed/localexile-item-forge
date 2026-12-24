using GameServer.Core;

namespace ItemForge;

/// <summary>
/// Chooses which stats a line stands for: the game words several alike, as "10% increased Attack Speed" for a weapon and for its
/// wearer. What the thing has already comes first, then what the game's own modifiers give things of that kind.
/// </summary>
/// <param name="own">The stats the thing has.</param>
/// <param name="usual">How many modifiers for things of its kind have each stat.</param>
/// <param name="local">Whether the thing has numbers of its own that a stat can change, as a weapon's damage.</param>
public sealed class Effects(Slots slots, IEnumerable<string> own, IReadOnlyDictionary<string, int> usual, bool local, string of, List<string> warnings)
{
    readonly HashSet<string> _own = new(own, StringComparer.Ordinal);

    public Slots Slots => slots;
    public string Of => of;
    public List<string> Warnings => warnings;

    public List<StatRange> Pick(List<List<StatRange>> readings)
    {
        var ordered = readings.Select(r => (Reading: r, Score: (r.Count(s => !_own.Contains(s.Stat)), r.Count(s => !usual.ContainsKey(s.Stat)),
            local ? 0 : r.Count(s => slots.IsLocal(s.Stat)), r.Count, -r.Sum(s => usual.GetValueOrDefault(s.Stat)))))
            .OrderBy(r => r.Score).ToList();
        if (ordered.Count > 1 && ordered[0].Score == ordered[1].Score)
            warnings.Add($"{of}: the game has several stats with these words. Used: {Names(ordered[0].Reading)}, not {string.Join(" or ", ordered.Skip(1).Take(3).Select(r => Names(r.Reading)))}; stats = {{ }} can name the other");
        return ordered[0].Reading;

        static string Names(List<StatRange> reading) => string.Join(" and ", reading.Select(s => s.Stat));
    }

    static readonly Dictionary<string, Dictionary<string, int>> Counted = new(StringComparer.Ordinal);

    /// <summary>How many modifiers that can roll on things of one of these kinds have each stat.</summary>
    /// <param name="kinds">The tags of each kind.</param>
    public static IReadOnlyDictionary<string, int> Usual(int domain, IReadOnlyList<IReadOnlySet<string>> kinds)
    {
        string key = $"{domain} {string.Join('|', kinds.Select(k => string.Join(',', k.Order(StringComparer.Ordinal))))}";
        lock (Counted)
        {
            if (Counted.TryGetValue(key, out var known)) return known;
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var mod in Program.Items.Mods.All)
                if ((mod.Domain == domain || mod.Domain == 1) && kinds.Any(k => mod.WeightFor(k) > 0))
                    foreach (var stat in mod.Stats) counts[stat.Name] = counts.GetValueOrDefault(stat.Name) + 1;
            return Counted[key] = counts;
        }
    }
}
