using System.Text.Json;

namespace ItemForge;

/// <summary>
/// The passive tables with the edited passives, in this mod's files/, where the client finds them from its first read on: since
/// LECE 1.8 it reads them before client mods load. The client half keeps the table each is made from (the game's own, or
/// Raider Ascendancy's) in data/mods/itemforge/client/passives/, so the server half can make them again before the
/// client starts. Where a mod that makes its table from this one's (Pyro's Tweaks) has one in its own files/, the client reads
/// that one: it sorts after this mod's.
/// </summary>
public static class PassiveFiles
{
    /// <summary>The client reads Data/{language}/... for a language other than English ("").</summary>
    public static readonly string[] Languages = ["", "French/", "German/", "Japanese/", "Korean/", "Portuguese/", "Russian/", "Spanish/", "Thai/",
        "Traditional Chinese/", "Simplified Chinese/"];

    /// <summary>Mods whose passive table is made from this mod's, multiplied: never what this mod starts from.</summary>
    static readonly string[] MadeFromOurs = ["pyrostweaks", "pyrostweaks-core-patch"];

    public static string Name(string language) => $"Data/{language}{DatTable.Passives.Name}.datc64";

    static string In(string mods, string mod, string language) => Path.Combine(mods, mod, "files", Name(language).ToLowerInvariant());
    static string Base(string kept, string language) => Path.Combine(kept, "passives", language + DatTable.Passives.Name + ".datc64");

    /// <summary>By the passive's id, the new value of each changed column, as the server half wrote them; empty without the file.</summary>
    public static Dictionary<string, Dictionary<string, object>> Read(string path)
    {
        if (!File.Exists(path)) return [];
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.EnumerateObject().ToDictionary(c => c.Name, c => Value(c.Value)));

        static object Value(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!,
            JsonValueKind.Array => value.EnumerateArray().Select(v => v.GetInt64()).ToArray(),
            _ => value.GetInt64(),
        };
    }

    /// <summary>The table with the changes, and how many of them it has a passive for.</summary>
    public static (byte[] Table, int Count) Change(byte[] table, Dictionary<string, Dictionary<string, object>> changes)
    {
        var rows = DatTable.Passives.RowsBy("Id", table);
        var known = changes.Where(c => rows.ContainsKey(c.Key)).ToDictionary(c => rows[c.Key], c => c.Value);
        return (DatTable.Passives.Replace(table, known), known.Count);
    }

    /// <summary>What to change, from what the client reads now: not a copy of this mod, or of one that made its own from it, which may
    /// hold earlier edits. In its place comes the copy another mod brings, the last by name as the client takes it, else the game's.</summary>
    public static byte[]? Original(string mods, string language, byte[]? now, Func<byte[]?> stock)
    {
        if (now is null || !MadeFromOurs.Append("itemforge").Any(m => In(mods, m, language) is var path && File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(now)))
            return now;
        string? other = new DirectoryInfo(mods).EnumerateDirectories()
            .Where(m => !m.Name.StartsWith('.') && !MadeFromOurs.Append("itemforge").Contains(m.Name, StringComparer.OrdinalIgnoreCase))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Select(m => In(mods, m.Name, language)).LastOrDefault(File.Exists);
        return other is null ? stock() : File.ReadAllBytes(other);
    }

    /// <summary>Keeps the table the changes are made to, and whether it is from a game with Raider Ascendancy.</summary>
    public static void Keep(string mods, string kept, string language, byte[] original) => Alone(() =>
    {
        Put(Base(kept, language), original);
        Put(From(kept, language), [(byte)(HasRaider(mods) ? '1' : '0')]);
    });

    static string From(string kept, string language) => Base(kept, language) + ".raider";

    /// <summary>Raider Ascendancy also changes the tree's layout: a table with its passives doesn't fit without it, nor the other way round.</summary>
    static bool HasRaider(string mods) => Directory.Exists(Path.Combine(mods, "raiderascendancy", "files"));

    /// <summary>Makes this mod's files again from the kept tables and the changes in client/passives.json; none without changes, or for a
    /// language whose table isn't kept or no longer fits (the client half then keeps the right one).</summary>
    /// <returns>What went wrong, by language; empty when all is done.</returns>
    public static List<string> Write(string mods, string kept)
    {
        var failed = new List<string>();
        string own = Path.Combine(mods, "itemforge");
        // The launcher has set the files of a disabled mod aside, and puts them back only where there are none.
        if (!Directory.Exists(own) || Directory.Exists(Path.Combine(own, "files.off")) && !Directory.Exists(Path.Combine(own, "files"))) return failed;
        Alone(() =>
        {
            // Read here, so that whichever half comes last writes the newest.
            var changes = Read(Path.Combine(kept, "passives.json"));
            string raider = HasRaider(mods) ? "1" : "0";
            foreach (string language in Languages)
                try
                {
                    string from = Base(kept, language), to = In(mods, "itemforge", language);
                    if (changes.Count > 0 && File.Exists(from) && File.Exists(From(kept, language)) && File.ReadAllText(From(kept, language)) == raider)
                        Put(to, Change(File.ReadAllBytes(from), changes).Table);
                    else if (File.Exists(to)) File.Delete(to);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException or ArgumentException)
                {
                    failed.Add($"{Name(language)}: {e.Message}");
                }
        });
        return failed;
    }

    /// <summary>The server and the client both write these files: one at a time.</summary>
    static void Alone(Action work)
    {
        using var turn = new Mutex(false, "LocalExile.itemforge.passives");
        bool have;
        try { have = turn.WaitOne(TimeSpan.FromSeconds(10)); }
        catch (AbandonedMutexException) { have = true; }
        if (!have) throw new IOException("the passive tables are in use");
        try { work(); }
        finally { turn.ReleaseMutex(); }
    }

    static void Put(string path, byte[] bytes)
    {
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", bytes);
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
