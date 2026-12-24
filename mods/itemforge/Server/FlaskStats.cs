using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace ItemForge;

/// <summary>
/// The server takes only the stats from a running utility flask that the game's flasks have, and leaves out any other. For the
/// flasks with changed effects this gives the character those too, while the flask runs or Mageblood keeps it up.
/// </summary>
public sealed class FlaskStats(string owner) : IDisposable
{
    const int Flag = 4;

    readonly List<IDisposable> _hooks = [];
    volatile Dictionary<int, (uint Stat, int Value, bool Flag)[]> _flasks = [];

    /// <param name="changed">The utility flasks with changed effects, as the server has them now.</param>
    public void Apply(IEnumerable<UtilityFlasks.Utility> changed)
    {
        var stats = ClientTables.Table("Stats");
        _flasks = changed.Select(f => (f.BaseRow, Stats: f.Stats.Where(s => s.Value != 0 && UtilityFlasks.SupportOf(s.Stat) == UtilityFlasks.Support.Unsupported)
            .Select(s => (s.Stat, s.Value, stats[(int)s.Stat - 1].IntOrNull("Semantics") == Flag)).ToArray())).Where(f => f.Stats.Length > 0).ToDictionary(f => f.BaseRow, f => f.Stats);
        if (_flasks.Count == 0) Dispose();
        else if (_hooks.Count == 0)
        {
            _hooks.Add(GameEvents.PlayerStatSources.Add(owner, With));
            // The server works the character's stats out again for a flask, but not these: they come with what it wears.
            _hooks.Add(GameEvents.Combat.Add(owner, (player, happened) => { if (happened is ChargeEvent.FlaskUse && _flasks.Count > 0) Game.MarkPlayerStats(player, PlayerStatStep.Sources); }));
        }
    }

    Dictionary<uint, int> With(Player player, Dictionary<uint, int> sources)
    {
        var flasks = _flasks;
        if (flasks.Count == 0) return sources;
        int Get(uint stat) => sources.GetValueOrDefault(stat);
        if (Get(Stat.DisableUtilityFlasks) != 0 || Get(Stat.CannotBeAffectedByFlasks) != 0) return sources;
        // Two of one flask count once, as the game has it: the stronger of the two.
        var given = new Dictionary<(int Flask, uint Stat), int>();
        void Give(int flask, double effect)
        {
            if (flasks.TryGetValue(flask, out var stats))
                foreach (var (stat, value, flag) in stats)
                {
                    int now = flag ? value : UtilityFlasks.Scale(value, effect);
                    if (!given.TryGetValue((flask, stat), out int had) || Math.Abs((long)now) > Math.Abs((long)had)) given[(flask, stat)] = now;
                }
        }
        double time = Game.AreaTime(player);
        foreach (var running in player.UtilityFlaskEffects.All())
        {
            if (running.Started > time || time >= running.Ends || !flasks.ContainsKey(running.Flask.BaseRow)) continue;
            Give(running.Flask.BaseRow, running.EffectPower);
            Game.StatsChangeAt(running.Ends, () => Game.AreaTime(player));
        }
        var (left, right) = Game.MagebloodBounds(player, Get);
        if (left + right > 0)
        {
            var items = Game.ItemsFor(player);
            double ofMap = Math.Max(0, 100L + (Game.MapModsOf(player)?.Get(Stat.MapPlayerFlaskEffectPlusPctFinal) ?? 0)) / 100.0;
            var bar = Game.ItemsOf(player).Items(PlayerInventories.Flask);
            int Alone(InventoryItem flask) => Get(Stat.MagicFlaskEffectPlusPctIfNoFlasksAdjacent) is var bonus and not 0 && !bar.Any(other => Math.Abs(other.X - flask.X) == 1
                && items.ByHash(other.Item.TypeHash)?.Class.EndsWith("Flask", StringComparison.Ordinal) == true) ? bonus : 0;
            foreach (var flask in Game.MagebloodFlasks(bar, left, right, items))
                if (items.ByHash(flask.Item.TypeHash) is { } type && flasks.ContainsKey(type.Row))
                    Give(type.Row, FlaskEffectScaling.Multiplier(Get, player.Pools.Level,
                        ItemModStats.Local(flask.Item, items.Mods).GetValueOrDefault(Stat.LocalFlaskEffectPlusPct), Get(Stat.MagicUtilityFlaskEffectPlusPct) + Alone(flask)
                            + Game.AdjacentTinctureFlaskEffect(player, (byte)flask.X, Get, time), ofMap));
        }
        foreach (var ((_, stat), value) in given) sources[stat] = (int)Math.Clamp((long)Get(stat) + value, int.MinValue, int.MaxValue);
        return sources;
    }

    public void Dispose()
    {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
    }
}
