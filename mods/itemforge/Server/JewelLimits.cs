using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace ItemForge;

/// <summary>
/// How many jewels of one name can be on the passive tree. The server goes by the unique's own limit, or by the settings below for the
/// jewels it knows by what they do; the client by a table of its own, a row for each jewel that has a limit.
/// </summary>
public sealed class JewelLimits : IDisposable
{
    public const string Table = "UniqueJewelLimits";
    const int RowLength = 20;

    IReadOnlyDictionary<string, int> _ours = new Dictionary<string, int>();
    IReadOnlyDictionary<string, int>? _before, _written;

    /// <summary>The keys the server looks a jewel's limit up by.</summary>
    static IEnumerable<string> KeysOf(string name) => name switch
    {
        "Grand Spectrum" => ["grand_spectrum"],
        "Impossible Escape" => ["impossible_escape"],
        _ => ["radius:" + name],
    };

    /// <param name="limits">By the jewel's name.</param>
    public void Apply(IReadOnlyDictionary<string, int> limits)
    {
        _ours = limits;
        var now = LimitSettings.Default.All;
        // Not what this one left: the server read its settings again.
        if (!ReferenceEquals(now, _written)) _before = now;
        if (limits.Count == 0 && !ReferenceEquals(now, _written)) return;
        var all = new Dictionary<string, int>(_before!, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, limit) in limits)
            foreach (string key in KeysOf(name)) all[key] = limit;
        LimitSettings.Default.Replace(all);
        _written = LimitSettings.Default.All;
    }

    /// <summary>Puts them there again when the server has read its settings anew.</summary>
    public void Look()
    {
        if (_ours.Count > 0 && !ReferenceEquals(LimitSettings.Default.All, _written)) Apply(_ours);
    }

    public void Dispose()
    {
        if (_written is not null && ReferenceEquals(LimitSettings.Default.All, _written)) LimitSettings.Default.Replace(_before!);
        (_written, _ours) = (null, new Dictionary<string, int>());
    }

    /// <summary>The client's table with these limits: the jewel's own row changed, or one more at the end for a jewel without.</summary>
    /// <param name="limits">By the jewel's name.</param>
    public static Func<byte[], byte[]> Shown(IReadOnlyDictionary<string, int> limits)
    {
        // By the rows of Words, which the jewel's own row names it by; several have the same text.
        var rows = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var word in ClientTables.Table("Words"))
            foreach (string? text in new[] { word.TextOrNull("Text"), word.TextOrNull("Text2") }.Distinct())
                if (text is not null && limits.ContainsKey(text))
                    (rows.TryGetValue(text, out var of) ? of : rows[text] = []).Add(word.Index);
        return original =>
        {
            int count = BinaryPrimitives.ReadInt32LittleEndian(original), data = 4 + count * RowLength;
            if (count < 0 || original.Length < data + 8 || original.AsSpan(data, 8).IndexOfAnyExcept((byte)0xBB) >= 0) throw new InvalidDataException("it is not laid out as expected");
            byte[] table = [.. original];
            var more = new List<byte>();
            foreach (var (name, limit) in limits)
            {
                if (!rows.TryGetValue(name, out var words)) continue;
                bool found = false;
                for (int at = 4; at < data; at += RowLength)
                {
                    if (!words.Contains((int)BinaryPrimitives.ReadInt64LittleEndian(table.AsSpan(at)))) continue;
                    BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(at + 16), limit);
                    found = true;
                }
                if (found) continue;
                byte[] row = new byte[RowLength];
                BinaryPrimitives.WriteInt64LittleEndian(row, words[0]);
                BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(16), limit);
                more.AddRange(row);
            }
            if (more.Count == 0) return table;
            BinaryPrimitives.WriteInt32LittleEndian(table, count + more.Count / RowLength);
            return [.. table[..data], .. more, .. table[data..]];
        };
    }
}
