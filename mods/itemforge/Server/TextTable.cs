using System.Buffers.Binary;
using System.Text;

namespace ItemForge;

/// <summary>
/// A client table with some texts replaced. A table is a row count, rows of one length, then eight 0xBB bytes and the
/// strings (UTF-16, ended by four zero bytes), which the rows' 64-bit offsets count from. New texts go at the end and
/// their rows point there, so nothing else moves.
/// </summary>
/// <param name="KeyAt">Where a row has its 32-bit key.</param>
/// <param name="TextsAt">Where a row has the offsets of its text.</param>
public sealed record TextTable(string Name, int RowLength, int KeyAt, int[] TextsAt)
{
    /// <summary>FlavourText: Id, HASH16 (as an i32), Text.</summary>
    public static readonly TextTable Flavour = new("FlavourText", 20, 8, [12]);

    /// <summary>Words, with the uniques' names: Wordlist, Text, SpawnWeight_Tags, SpawnWeight_Values, HASH32, Text2, Inflection.</summary>
    public static readonly TextTable Words = new("Words", 64, 44, [4, 48]);

    public string Path => $"Data/{Name}.datc64";

    /// <summary>The changed table and how many rows it changed, or null when the file is not laid out as expected.</summary>
    public (byte[] Table, int Changed)? Replace(byte[] table, IReadOnlyDictionary<uint, string> texts)
    {
        if (table.Length < 12) return null;
        int rows = BinaryPrimitives.ReadInt32LittleEndian(table);
        long strings = 4L + (long)rows * RowLength;
        if (rows <= 0 || strings + 8 > table.Length || table.AsSpan((int)strings, 8).ContainsAnyExcept((byte)0xBB)) return null;

        var added = new MemoryStream();
        added.Write(table);
        int changed = 0;
        for (int row = 0; row < rows; row++)
        {
            int at = 4 + row * RowLength;
            if (!texts.TryGetValue(BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(at + KeyAt)), out string? text)) continue;
            long offset = added.Length - strings;
            added.Write(Encoding.Unicode.GetBytes(text.Replace("\r", "").Replace("\n", "\r\n")));
            added.Write([0, 0, 0, 0]);
            foreach (int textAt in TextsAt) BinaryPrimitives.WriteInt64LittleEndian(added.GetBuffer().AsSpan(at + textAt), offset);
            changed++;
        }
        return (added.ToArray(), changed);
    }
}
