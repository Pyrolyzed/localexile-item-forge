using System.Buffers.Binary;
using System.Text;

namespace ItemForge;

/// <summary>
/// A client table with some values replaced. As in <see cref="TextTable"/>, a list or text that changes is added at the end
/// and its row points there, so every other byte stays.
/// </summary>
public sealed record DatTable(string Name, int RowLength, IReadOnlyDictionary<string, (int At, DatTable.Kind Kind)> Columns)
{
    public enum Kind { Whole, Real, Text, Wholes, Reals, Rows }

    static DatTable Of(string name, int length, params (string Name, int At, Kind Kind)[] columns) =>
        new(name, length, columns.ToDictionary(c => c.Name, c => (c.At, c.Kind)));

    /// <summary>The columns Item Forge changes for gems, with their place in a row (client 3.29.3).</summary>
    public static readonly DatTable[] Gems =
    [
        Of("GrantedEffectsPerLevel", 120, ("PlayerLevelReq", 20, Kind.Real), ("CostMultiplier", 24, Kind.Whole), ("StoredUses", 28, Kind.Whole),
            ("Cooldown", 32, Kind.Whole), ("VaalSouls", 40, Kind.Whole), ("VaalStoredUses", 44, Kind.Whole), ("SoulGainPreventionDuration", 56, Kind.Whole),
            ("AttackSpeedMultiplier", 60, Kind.Whole), ("CostAmounts", 68, Kind.Wholes), ("CostTypes", 84, Kind.Rows),
            ("ManaReservationFlat", 100, Kind.Whole), ("ManaReservationPercent", 104, Kind.Whole), ("LifeReservationFlat", 108, Kind.Whole),
            ("LifeReservationPercent", 112, Kind.Whole), ("AttackTime", 116, Kind.Whole)),
        Of("GrantedEffectStatSetsPerLevel", 184, ("PlayerLevelReq", 20, Kind.Real), ("SpellCritChance", 24, Kind.Whole), ("AttackCritChance", 28, Kind.Whole),
            ("BaseMultiplier", 32, Kind.Whole), ("DamageEffectiveness", 36, Kind.Whole), ("BaseResolvedValues", 40, Kind.Wholes),
            ("AdditionalStatsValues", 56, Kind.Wholes), ("AdditionalStats", 136, Kind.Rows), ("StatInterpolations", 152, Kind.Wholes),
            ("FloatStatsValues", 168, Kind.Reals)),
        Of("GrantedEffectStatSets", 68, ("ImplicitStats", 8, Kind.Rows), ("ConstantStats", 24, Kind.Rows), ("ConstantStatsValues", 40, Kind.Wholes)),
        Of("GrantedEffects", 235, ("CastTime", 95, Kind.Whole)),
        Of("GrantedEffectQualityStats", 80, ("StatsKeys", 16, Kind.Rows), ("StatsValuesPermille", 32, Kind.Wholes)),
        Of("ActiveSkills", 257, ("DisplayedName", 8, Kind.Text), ("Description", 16, Kind.Text), ("ActiveSkillTypes", 64, Kind.Rows)),
        Of("GemEffects", 132, ("Name", 8, Kind.Text), ("SupportText", 80, Kind.Text), ("GemTags", 96, Kind.Rows)),
        Of("BaseItemTypes", 374, ("Name", 32, Kind.Text)),
    ];

    /// <summary>The columns Item Forge changes for passives.</summary>
    public static readonly DatTable Passives = Of("PassiveSkills", 354, ("Id", 0, Kind.Text), ("Icon_DDSFile", 8, Kind.Text), ("Stats", 16, Kind.Rows),
        ("Stat1Value", 32, Kind.Whole), ("Stat2Value", 36, Kind.Whole), ("Stat3Value", 40, Kind.Whole), ("Stat4Value", 44, Kind.Whole),
        ("Name", 50, Kind.Text), ("FlavourText", 76, Kind.Text), ("SkillPointsGranted", 135, Kind.Whole), ("Stat5Value", 141, Kind.Whole),
        ("NameHardmode", 236, Kind.Text), ("Stat1ValueHardmode", 245, Kind.Whole), ("Stat2ValueHardmode", 249, Kind.Whole),
        ("Stat3ValueHardmode", 253, Kind.Whole), ("Stat4ValueHardmode", 257, Kind.Whole), ("Stat5ValueHardmode", 261, Kind.Whole),
        ("StatsHardmode", 265, Kind.Rows), ("SkillPointsGrantedHardmode", 281, Kind.Whole));

    /// <summary>The columns Item Forge changes for the masteries' choices; the client reads the table as it starts.</summary>
    public static readonly DatTable Masteries = Of("PassiveSkillMasteryEffects", 70, ("Stats", 10, Kind.Rows),
        ("Stat1Value", 26, Kind.Whole), ("Stat2Value", 30, Kind.Whole), ("Stat3Value", 34, Kind.Whole));

    /// <summary>Every row of the table by the text in one of its columns; the first of two with the same.</summary>
    public Dictionary<string, int> RowsBy(string column, byte[] table)
    {
        int rows = Rows(table), data = 4 + rows * RowLength, at = Columns[column].At;
        var result = new Dictionary<string, int>(rows, StringComparer.Ordinal);
        for (int row = 0; row < rows; row++)
        {
            long start = data + BinaryPrimitives.ReadInt64LittleEndian(table.AsSpan(4 + row * RowLength + at)), end = start;
            if (start < data || start >= table.Length) throw new InvalidDataException("it is not laid out as expected");
            while (end + 1 < table.Length && (table[end] | table[end + 1]) != 0) end += 2;
            result.TryAdd(Encoding.Unicode.GetString(table, (int)start, (int)(end - start)), row);
        }
        return result;
    }

    int Rows(byte[] table)
    {
        int rows = table.Length < 12 ? 0 : BinaryPrimitives.ReadInt32LittleEndian(table);
        long data = 4L + (long)rows * RowLength;
        return rows > 0 && data + 8 <= table.Length && !table.AsSpan((int)data, 8).ContainsAnyExcept((byte)0xBB) ? rows
            : throw new InvalidDataException("it is not laid out as expected");
    }

    /// <summary>The changes the server reads: words are only shown by the client. A row with none left is not in it.</summary>
    public Dictionary<int, Dictionary<string, object>> ForServer(IReadOnlyDictionary<int, Dictionary<string, object>> changes) =>
        changes.Select(r => (r.Key, Cells: r.Value.Where(c => Columns[c.Key].Kind != Kind.Text).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal)))
            .Where(r => r.Cells.Count > 0).ToDictionary(r => r.Key, r => r.Cells);

    /// <param name="changes">By row and column: long, double, string, long[] or double[].</param>
    public byte[] Replace(byte[] table, IReadOnlyDictionary<int, Dictionary<string, object>> changes)
    {
        int rows = Rows(table);
        long data = 4L + (long)rows * RowLength;
        if (changes.Keys.Any(r => r < 0 || r >= rows)) throw new InvalidDataException("it is not laid out as expected");
        var result = new MemoryStream(table.Length + 65536);
        result.Write(table);
        Span<byte> item = stackalloc byte[16];
        foreach (var (row, columns) in changes.OrderBy(c => c.Key))
            foreach (var (name, value) in columns)
            {
                var (at, kind) = Columns[name];
                int cell = 4 + row * RowLength + at;
                switch (kind)
                {
                    case Kind.Whole: BinaryPrimitives.WriteInt32LittleEndian(result.GetBuffer().AsSpan(cell), checked((int)(long)value)); break;
                    case Kind.Real: BinaryPrimitives.WriteSingleLittleEndian(result.GetBuffer().AsSpan(cell), (float)(double)value); break;
                    case Kind.Text:
                        long words = result.Length - data;
                        result.Write(Encoding.Unicode.GetBytes(((string)value).Replace("\r", "").Replace("\n", "\r\n")));
                        result.Write([0, 0, 0, 0]);
                        BinaryPrimitives.WriteInt64LittleEndian(result.GetBuffer().AsSpan(cell), words);
                        break;
                    default:
                        long start = result.Length - data;
                        int count = ((Array)value).Length;
                        for (int i = 0; i < count; i++)
                        {
                            item.Clear();
                            if (kind == Kind.Reals) BinaryPrimitives.WriteSingleLittleEndian(item, (float)((double[])value)[i]);
                            else if (kind == Kind.Rows) BinaryPrimitives.WriteInt64LittleEndian(item, ((long[])value)[i]);
                            else BinaryPrimitives.WriteInt32LittleEndian(item, checked((int)((long[])value)[i]));
                            result.Write(item[..(kind == Kind.Rows ? 16 : 4)]);
                        }
                        BinaryPrimitives.WriteInt64LittleEndian(result.GetBuffer().AsSpan(cell), count);
                        BinaryPrimitives.WriteInt64LittleEndian(result.GetBuffer().AsSpan(cell + 8), start);
                        break;
                }
            }
        return result.ToArray();
    }
}
