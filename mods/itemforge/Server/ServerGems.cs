using GameServer.Core;

namespace ItemForge;

/// <summary>
/// The server's catalogs of skills and supports, built again from the gem and weapon tables with the edited rows. The server asks for
/// them anew each time it needs one, so the new ones count at once; the game's own come back when no gem is changed.
/// </summary>
public sealed class ServerGems
{
    readonly Swap<SkillCatalog> _skills = new(() => Program.Skills, s => Program.Skills = s);
    // The Ruthless data loads with its first player.
    readonly Swap<SkillCatalog> _ruthless = new(() => Game.HardModeSkills, s => Game.HardModeSkills = s);
    readonly Swap<GemSupports> _supports = new(() => Game.Supports, s => Game.Supports = s);
    readonly Swap<GolemCatalog> _golems = new(() => Game.GolemData, g => Game.GolemData = g);
    ClientTable[]? _tables;
    string _owner = "";

    /// <param name="changes">By table and row, the new value of each changed column; empty for the game's own.</param>
    /// <param name="owner">The mod's id.</param>
    public void Apply(IReadOnlyDictionary<string, Dictionary<int, Dictionary<string, object>>> changes, string owner)
    {
        var edited = DatTable.Gems.Append(DatTable.WeaponTypes).Where(t => changes.ContainsKey(t.Name)).Select(t => (t.Name, Rows: t.ForServer(changes[t.Name])))
            .Where(t => t.Rows.Count > 0).ToDictionary(t => t.Name, t => Changed(ClientTables.Table(t.Name), t.Rows));
        _tables = edited.Count == 0 ? null : [.. ClientTables.Names.Select(n => edited.GetValueOrDefault(n) ?? ClientTables.Table(n))];
        using var _ = _tables is null ? null : ClientTables.Use(_tables);
        _skills.To(_tables is null ? null : () => new());
        _ruthless.To(_tables is null ? null : () => new("data", hardMode: true));
        _supports.To(_tables is null ? null : () => new());
        _golems.To(_tables is null ? null : () => new());
        // What worn items grant holds the catalog it was made with.
        if (Game.Supports is not null) Game.LoadWornGrantedSkillsData();
        _owner = owner;
        WorkOutAgain(_owner);
    }

    /// <summary>Gives the Ruthless data the changes too once the game has loaded it.</summary>
    public void Look()
    {
        if (_tables is null || !_ruthless.New) return;
        using var _ = ClientTables.Use(_tables);
        _ruthless.To(() => new("data", hardMode: true));
        WorkOutAgain(_owner);
    }

    /// <summary>The server keeps each player's worked out skills and defences until something they come from changes, and doesn't count the
    /// catalogs. A hook that comes and goes does count.</summary>
    public static void WorkOutAgain(string owner) => GameHooks.SkillTypes.Add(owner, (_, _) => null).Dispose();

    public static ClientTable Changed(ClientTable table, IReadOnlyDictionary<int, Dictionary<string, object>> changes)
    {
        string[] columns = [.. table.Columns];
        return ClientTable.FromRows(table.Name, [.. table.Select(row =>
        {
            var cells = new Dictionary<string, object?>(columns.Length, StringComparer.Ordinal);
            changes.TryGetValue(row.Index, out var changed);
            foreach (string column in columns)
                cells[column] = changed?.GetValueOrDefault(column) is { } value ? value is double whole && whole == Math.Floor(whole) ? (long)whole : value : row.Get(column);
            return (IReadOnlyDictionary<string, object?>)cells;
        })]);
    }
}
