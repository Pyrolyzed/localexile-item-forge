using GameServer.Core;

namespace ItemForge;

/// <summary>
/// The server's passive trees, the characters' and the Atlas, built again from the passive and mastery tables with the edited rows. A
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

    /// <param name="changes">By table (passives, masteries' choices) and row, the new value of each changed column; empty for the game's own.</param>
    public void Apply(IReadOnlyDictionary<string, Dictionary<int, Dictionary<string, object>>> changes)
    {
        var edited = changes.Where(c => c.Value.Count > 0).ToDictionary(c => c.Key, c => ServerGems.Changed(ClientTables.Table(c.Key), c.Value));
        _tables = edited.Count == 0 ? null : [.. ClientTables.Names.Select(n => edited.GetValueOrDefault(n) ?? ClientTables.Table(n))];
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
