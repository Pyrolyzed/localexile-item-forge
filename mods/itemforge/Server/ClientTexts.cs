using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace ItemForge;

/// <summary>
/// The client's tables with the changes of edited items. It reads them in its first half second, before any client mod
/// runs, so the changed ones must be on disk before it starts, which is after the server. The client takes a table from
/// Client/Mods/.merged-cache, where the mod installer puts the ones that mods add rows to, before any mod's own files:
/// <list type="bullet">
/// <item>a table there is changed in place, its original kept in data/mods/itemforge/client/;</item>
/// <item>one that another mod brings is changed from that mod's copy, and put there so both mods' changes show;</item>
/// <item>any other is written to this mod's files, made from the game's own, which the client half leaves in
/// data/mods/itemforge/client/stock/ when it runs.</item>
/// </list>
/// </summary>
public sealed class ClientTexts(string clientFolder, string keptFolder, Action<string> log)
{
    static readonly string[] Tables = [TextTable.Words.Name, TextTable.Flavour.Name, .. DatTable.Gems.Select(t => t.Name), DatTable.Masteries.Name,
        DatTable.Mods.Name, .. DatTable.Bases.Select(t => t.Name), DatTable.Buffs.Name, DatTable.ClientStrings.Name, JewelLimits.Table];

    string Merged(string table) => Path.Combine(clientFolder, "Mods", ".merged-cache", "Data", table + ".datc64");
    string Own(string table) => Path.Combine(clientFolder, "Mods", "itemforge", "files", "Data", table + ".datc64");
    string Kept(string table) => Path.Combine(keptFolder, table + ".datc64");
    /// <summary>The hashes of every table this mod put in the original's place: anything else there is a new original.</summary>
    string Ours(string table) => Kept(table) + ".ours";
    /// <summary>There when the merged table is this mod's alone, so no original goes back.</summary>
    string Made(string table) => Kept(table) + ".made";
    string Stock(string table) => Path.Combine(keptFolder, "stock", table + ".datc64");

    /// <summary>Another mod's copy of the table: the one the client would take, which is the last by name.</summary>
    string? Other(string table)
    {
        var mods = new DirectoryInfo(Path.Combine(clientFolder, "Mods"));
        return !mods.Exists ? null : mods.EnumerateDirectories().Where(m => !m.Name.StartsWith('.') && !m.Name.Equals("itemforge", StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).SelectMany(m => new[] { "files", "client" }.Select(f => Path.Combine(m.FullName, f, "Data", table + ".datc64")))
            .LastOrDefault(File.Exists);
    }

    /// <summary>A description file of the game, or null when the client half hasn't kept it yet.</summary>
    public string? Text(string name) => Path.Combine(keptFolder, "stock", name + ".txt") is var path && File.Exists(path) ? File.ReadAllText(path) : null;

    /// <summary>Changes when a table is written by anyone, as by the installer.</summary>
    public string Stamp() => string.Join(' ', Tables.SelectMany(t => new[] { Merged(t), Other(t), Stock(t) }).Select(Time));

    /// <summary>Changes with these description files of the game.</summary>
    public string TextStamp(IEnumerable<string> files) => string.Join(' ', files.Select(f => Time(Path.Combine(keptFolder, "stock", f + ".txt"))));

    static long Time(string? path) => path is not null && new FileInfo(path) is { Exists: true } file ? file.LastWriteTimeUtc.Ticks : 0;

    int _failures;
    /// <summary>Whether a table could not be written, as when another program had it open, and is worth another try.</summary>
    public bool Again => _failures is > 0 and < 4;

    /// <summary>Gives the client these changes and no others; it shows them from its next start.</summary>
    /// <param name="changes">What to do with a table's bytes, by its name.</param>
    /// <param name="keystones">What changes in the text of passives.</param>
    public void Write(IReadOnlyDictionary<string, Func<byte[], byte[]>> changes, IReadOnlyList<Keystones.Change>? keystones = null)
    {
        bool failed = false;
        try { WriteText(Passives.TextFiles[0], keystones ?? []); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            failed = e is not InvalidDataException;
            log($"the client keeps the {Passives.TextFiles[0]} it had: {e.Message}");
        }
        foreach (string table in Tables)
            try { Write(table, changes.GetValueOrDefault(table)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException)
            {
                failed |= e is IOException or UnauthorizedAccessException;
                log($"the client keeps the {table} it had: {e.Message}");
            }
        _failures = failed ? _failures + 1 : 0;
    }

    /// <summary>No mod installer merges the description files, so a changed one goes to this mod's files, made from the game's own.</summary>
    void WriteText(string name, IReadOnlyList<Keystones.Change> changes)
    {
        string mod = Path.Combine(clientFolder, "Mods", "itemforge"), own = Path.Combine(mod, "files", "Metadata", "StatDescriptions", name + ".txt");
        if (changes.Count == 0) { Remove(own); return; }
        // The launcher has set the files of a disabled mod aside, and puts them back only where there are none.
        if (Text(name) is not { } text || !Directory.Exists(mod) || Directory.Exists(Path.Combine(mod, "files.off")) && !Directory.Exists(Path.Combine(mod, "files"))) return;
        Put(own, [.. System.Text.Encoding.Unicode.GetPreamble(), .. System.Text.Encoding.Unicode.GetBytes(Keystones.Shown(text, changes))]);
    }

    /// <summary>Whether a merged table still has the changes of the last run, which then didn't stop by itself: the server has read those as the game's.</summary>
    public bool Left() => Tables.Any(t => File.Exists(Merged(t)) && File.Exists(Kept(t)) && File.Exists(Ours(t)) && File.ReadAllLines(Ours(t)).Contains(Hash(File.ReadAllBytes(Merged(t)))));

    /// <summary>Changed names or flavour texts for <see cref="Write(IReadOnlyDictionary{string, Func{byte[], byte[]}})"/>.</summary>
    public Func<byte[], byte[]> Texts(TextTable table, IReadOnlyDictionary<uint, string> texts) => original =>
    {
        if (table.Replace(original, texts) is not var (changed, count)) throw new InvalidDataException("it is not laid out as expected");
        if (count < texts.Count) log($"the client's {table.Name} lacks {texts.Count - count} of the {texts.Count} changed texts");
        return changed;
    };

    void Write(string table, Func<byte[], byte[]>? change)
    {
        string? vouched = Vouched(table);
        byte[]? now = File.Exists(Merged(table)) ? File.ReadAllBytes(Merged(table)) : null;
        bool ours = now is not null && File.Exists(Ours(table)) && File.ReadAllLines(Ours(table)).Contains(Hash(now)), made = ours && File.Exists(Made(table));
        if (now is not null && !made)
        {
            Remove(Own(table));
            Remove(Made(table));
            byte[] original = ours && File.Exists(Kept(table)) ? File.ReadAllBytes(Kept(table)) : now;
            if (change is null)
            {
                if (ours) Replace(table, original, vouched);
                Remove(Ours(table));
                Remove(Kept(table));
                return;
            }
            byte[] changed = change(original);
            // What undoes it comes first.
            Put(Kept(table), original);
            if (!ours) Remove(Ours(table));
            PutOurs(changed);
            return;
        }

        string? other = change is null ? null : Other(table);
        if (other is not null)
        {
            byte[] changed = change!(File.ReadAllBytes(other));
            Put(Made(table), []);
            PutOurs(changed);
            Remove(Own(table));
            return;
        }
        if (made) Remove(Merged(table));
        Remove(Made(table));
        Remove(Ours(table));
        Remove(Kept(table));
        if (change is null) Remove(Own(table));
        else if (!File.Exists(Stock(table))) log($"the changes to {table} show from the second start of the game on");
        else if (Directory.Exists(Path.Combine(clientFolder, "Mods", "itemforge"))) Put(Own(table), change(File.ReadAllBytes(Stock(table))));

        void PutOurs(byte[] bytes)
        {
            Directory.CreateDirectory(keptFolder);
            if (!File.Exists(Ours(table)) || !File.ReadAllLines(Ours(table)).Contains(Hash(bytes))) File.AppendAllLines(Ours(table), [Hash(bytes)]);
            Replace(table, bytes, vouched);
        }
    }

    /// <summary>The installer writes down what each merged table is, and a server refuses to start with one that is another: after a
    /// stop without warning this table would still be there.</summary>
    /// <param name="vouched">What <see cref="Vouched"/> said when the table was read.</param>
    void Replace(string table, byte[] bytes, string? vouched)
    {
        string path = Merged(table);
        // The launcher and LECE put a whole new folder there when the mods change: this was made from the table before that.
        if (vouched is not null && Vouched(table) != vouched) throw new IOException("the tables that mods share were just made again");
        byte[]? before = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var written = File.GetLastWriteTimeUtc(path);
        Put(path, bytes);
        try { RecordForServer(table, bytes); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The server would not start with a table it has no record of.
            if (before is null) Remove(path);
            else { Put(path, before); File.SetLastWriteTimeUtc(path, written); }
            throw;
        }
        // Last, so that being cut off before it costs no more than those tables being made again.
        if (vouched is not null) RecordForClient(table, vouched);
    }

    void RecordForServer(string table, byte[] bytes)
    {
        string path = Path.Combine(clientFolder, "Mods", ".merged-cache", "content-row-map.json");
        if (!File.Exists(path)) return;
        try
        {
            string text = Patiently(() => File.ReadAllText(path)), now = Hash(bytes).ToLowerInvariant();
            using var map = System.Text.Json.JsonDocument.Parse(text);
            if (map.RootElement.TryGetProperty("tables", out var tables) && tables.TryGetProperty(table, out var entry) && entry.TryGetProperty("tableSha256", out var hash)
                && hash.GetString() is { Length: 64 } old && !old.Equals(now, StringComparison.OrdinalIgnoreCase)) Put(path, System.Text.Encoding.UTF8.GetBytes(text.Replace(old, now)));
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { log($"content-row-map.json could not be read: {e.Message}"); }
    }

    string Fingerprint => Path.Combine(clientFolder, "Mods", ".merged-cache", ".merge-fingerprint.json");

    /// <summary>What LECE wrote down of its merged tables, and the name it has this one under; null when it has none.</summary>
    (JsonNode Root, JsonObject Outputs, string Key)? Fingerprinted(string table)
    {
        if (!File.Exists(Fingerprint)) return null;
        try
        {
            string name = $"Data/{table}.datc64";
            return Patiently(() => JsonNode.Parse(File.ReadAllText(Fingerprint))) is JsonObject root && root["outputs"] is JsonObject outputs
                && outputs.FirstOrDefault(o => o.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Key is { } key ? (root, outputs, key) : null;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            log($".merge-fingerprint.json could not be read: {e.Message}");
            return null;
        }
    }

    JsonArray SizeAndTime(string table) => new FileInfo(Merged(table)) is var file ? [file.Length, file.LastWriteTimeUtc.Ticks] : [];

    /// <summary>What LECE made the tables from, when the merged one is still the one it wrote down. A damaged one isn't (null), and must not
    /// become it: LECE makes it again.</summary>
    string? Vouched(string table) => File.Exists(Merged(table)) && Fingerprinted(table) is var (root, outputs, key) && JsonNode.DeepEquals(outputs[key], SizeAndTime(table))
        ? MadeOf(root) : null;

    static string MadeOf(JsonNode root) => $"{root["fingerprint"]} {root["digest"]}";

    /// <summary>LECE keeps the size and time of each merged table. Where one differs, it and the launcher make all of them again as a
    /// client starts, without the changes: with the server already running, it would write them again too late for that client.</summary>
    void RecordForClient(string table, string vouched)
    {
        if (Fingerprinted(table) is not var (root, outputs, key) || MadeOf(root) != vouched) return;
        var now = SizeAndTime(table);
        if (JsonNode.DeepEquals(outputs[key], now)) return;
        outputs[key] = now;
        try { Put(Fingerprint, System.Text.Encoding.UTF8.GetBytes(root.ToJsonString())); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"the client may start without the changes to {table} until LocalExile is restarted: {e.Message}"); }
    }

    /// <summary>LECE and the launcher have these files open for a moment when they look at them.</summary>
    static T Patiently<T>(Func<T> work)
    {
        for (int left = 10; ; left--)
            try { return work(); }
            catch (Exception e) when (left > 0 && (e is UnauthorizedAccessException or IOException and not (FileNotFoundException or DirectoryNotFoundException))) { Thread.Sleep(50); }
    }

    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    static void Remove(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    static void Put(string path, byte[] bytes)
    {
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", bytes);
        Patiently(() => { File.Move(path + ".tmp", path, overwrite: true); return true; });
    }
}
