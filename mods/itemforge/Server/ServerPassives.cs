using GameServer.Core;

namespace ItemForge;

/// <summary>
/// The server's passive trees, the characters' and the Atlas, built again from the passive table with the edited rows. A
/// mod that multiplies what passives give works on the new ones as on the game's.
/// </summary>
public sealed class ServerPassives
{
    readonly Swap<PassiveTree> _tree = new(() => Program.Passives, t => Program.Passives = t);
    readonly Swap<AtlasPassives> _atlas = new(() => Game.AtlasPassiveNodes, t => Game.AtlasPassiveNodes = t);
    // The Ruthless data loads with its first player.
    readonly Swap<PassiveTree> _ruthlessTree = new(() => Game.HardModePassives, t => Game.HardModePassives = t);
    readonly Swap<AtlasPassives> _ruthlessAtlas = new(() => Game.HardModeAtlasPassives, t => Game.HardModeAtlasPassives = t);
    ClientTable[]? _tables;

    /// <param name="changes">By row, the new value of each changed column; empty for the game's own.</param>
    public void Apply(IReadOnlyDictionary<int, Dictionary<string, object>> changes)
    {
        string name = DatTable.Passives.Name;
        var edited = changes.Count == 0 ? null : ServerGems.Changed(ClientTables.Table(name), changes);
        _tables = edited is null ? null : [.. ClientTables.Names.Select(n => n == name ? edited : ClientTables.Table(n))];
        using var _ = _tables is null ? null : ClientTables.Use(_tables);
        _tree.To(_tables is null ? null : () => new());
        _atlas.To(_tables is null ? null : () => new());
        Ruthless();
    }

    void Ruthless()
    {
        _ruthlessTree.To(_tables is null ? null : () => new("data", hardMode: true));
        _ruthlessAtlas.To(_tables is null ? null : () => new("data", hardMode: true));
    }

    /// <summary>Gives the Ruthless trees the changes too once the game has loaded them.</summary>
    public void Look()
    {
        if (_tables is null || !(_ruthlessTree.New || _ruthlessAtlas.New)) return;
        using var _ = ClientTables.Use(_tables);
        Ruthless();
    }
}
