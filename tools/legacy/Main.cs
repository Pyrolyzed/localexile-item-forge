using GameServer.Core;
using ItemForge;
using ItemForge.Tools;

/// <summary>legacy &lt;what extract.py wrote&gt; &lt;the client's description files&gt; &lt;target&gt; [uniques|gems|trees], run in a folder with a data folder.</summary>
// The server has a Program of its own, which the mod's sources mean.
static class LegacyTool
{
    static int Main(string[] args)
    {
        if (args.Length < 3) { Console.Error.WriteLine("Run build-legacy.ps1."); return 1; }
        string? Read(string name) => Path.Combine(args[1], name + ".txt") is var path && File.Exists(path) ? File.ReadAllText(path) : null;

        ClientTables.LoadAll();
        GameTables.Isolated(() => GameData.Open("data/world.db"));
        WorldLoader.Load();
        Game.LoadSettingsData();
        var text = new ModText(StatDescriptions.Load());
        var catalog = new UniqueCatalog(Program.Items);
        new Legacy(args[0], args[2], new Uniques(Program.Items, catalog, [.. catalog.All], text), new Gems(Read), new Passives(Read), new Masteries(Read), text)
            .Run(args.ElementAtOrDefault(3));
        return 0;
    }
}
