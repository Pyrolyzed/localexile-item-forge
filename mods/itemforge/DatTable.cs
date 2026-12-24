using System.Buffers.Binary;
using System.Text;

namespace ItemForge;

/// <summary>
/// A client table with some values replaced. As in <see cref="TextTable"/>, a list or text that changes is added at the end
/// and its row points there, so every other byte stays.
/// </summary>
public sealed record DatTable(string Name, int RowLength, IReadOnlyDictionary<string, (int At, DatTable.Kind Kind)> Columns)
{
    public enum Kind { Whole, Real, Text, Wholes, Reals, Rows, Row, Flag, Short }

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
        Of("BaseItemTypes", 374, ("Id", 0, Kind.Text), ("Name", 32, Kind.Text), ("DropLevel", 48, Kind.Whole), ("Implicit_ModsKeys", 68, Kind.Rows)),
    ];

    /// <summary>The columns Item Forge changes for modifiers. A stat's range is there twice: Ruthless can have its own.</summary>
    public static readonly DatTable Mods = Of("Mods", 654, [("Id", 0, Kind.Text), ("HASH16", 8, Kind.Short), ("Level", 26, Kind.Whole), ("Domain", 94, Kind.Whole), ("Name", 98, Kind.Text),
        ("GenerationType", 106, Kind.Whole), ("GrantedEffectsPerLevelKeys", 206, Kind.Rows), ("MonsterOnDeath", 428, Kind.Text),
        ("HasHardmodeStatValues", 524, Kind.Flag), ("BuffTemplate1", 589, Kind.Row), ("BuffTemplate2", 617, Kind.Rows), ("GrantedEffectRuthless", 637, Kind.Rows),
        ("SpawnWeight_TagsKeys", 158, Kind.Rows), ("SpawnWeight_Values", 174, Kind.Wholes),
        ("GenerationWeight_TagsKeys", 334, Kind.Rows), ("GenerationWeight_Values", 350, Kind.Wholes),
        ("MaxLevel", 407, Kind.Whole),
        .. new[] { 126, 134, 142, 150, 278, 383, 456, 496 }.SelectMany((at, i) => new[]
        {
            ($"Stat{i + 1}Min", at, Kind.Whole), ($"Stat{i + 1}Max", at + 4, Kind.Whole),
            ($"Stat{i + 1}MinHardmode", 525 + 8 * i, Kind.Whole), ($"Stat{i + 1}MaxHardmode", 529 + 8 * i, Kind.Whole),
        }), .. new[] { 30, 46, 62, 78, 286, 391, 464, 480 }.Select((at, i) => ($"StatsKey{i + 1}", at, Kind.Row))]);

    /// <summary>Every list in a modifier's row, with the length of what it lists.</summary>
    public static readonly (int At, int Size)[] ModLists = [(110, 16), (158, 16), (174, 4), (190, 16), (206, 16), (222, 4), (246, 16), (262, 16), (302, 16), (318, 16), (334, 16), (350, 4),
        (366, 16), (412, 16), (440, 16), (508, 16), (617, 16), (637, 16)];

    /// <summary>The places in a modifier's row that say which modifier it is: its id and its two hashes.</summary>
    public static readonly (int At, int Length)[] ModIdentity = [(0, 8), (8, 2), (613, 4)];

    /// <summary>What a utility flask gives while it lasts: these stats, with the flask's own values, and flags.</summary>
    public static readonly DatTable Buffs = Of("BuffDefinitions", 314, ("StatsKeys", 26, Kind.Rows), ("GrantedFlags", 204, Kind.Rows), ("GrantedStats", 220, Kind.Rows));

    public static readonly DatTable WeaponTypes = Of("WeaponTypes", 40, ("Critical", 16, Kind.Whole), ("Speed", 20, Kind.Whole),
        ("DamageMin", 24, Kind.Whole), ("DamageMax", 28, Kind.Whole), ("RangeMax", 32, Kind.Whole));

    /// <summary>The columns Item Forge changes for base items and scarabs, besides those in BaseItemTypes.</summary>
    public static readonly DatTable[] Bases =
    [
        WeaponTypes,
        Of("ArmourTypes", 60, ("ArmourMin", 16, Kind.Whole), ("ArmourMax", 20, Kind.Whole), ("EvasionMin", 24, Kind.Whole), ("EvasionMax", 28, Kind.Whole),
            ("EnergyShieldMin", 32, Kind.Whole), ("EnergyShieldMax", 36, Kind.Whole), ("WardMin", 44, Kind.Whole), ("WardMax", 48, Kind.Whole)),
        Of("ShieldTypes", 20, ("Block", 16, Kind.Whole)),
        Of("ComponentAttributeRequirements", 20, ("ReqStr", 8, Kind.Whole), ("ReqDex", 12, Kind.Whole), ("ReqInt", 16, Kind.Whole)),
        // The second of a pair is the Ruthless one.
        Of("ComponentCharges", 24, ("MaxCharges", 8, Kind.Whole), ("PerCharge", 12, Kind.Whole), ("MaxCharges2", 16, Kind.Whole), ("PerCharge2", 20, Kind.Whole)),
        Of("Flasks", 92, ("LifePerUse", 28, Kind.Whole), ("ManaPerUse", 32, Kind.Whole), ("RecoveryTime", 36, Kind.Whole), ("BuffStatValues", 56, Kind.Wholes),
            ("RecoveryTime2", 72, Kind.Whole), ("BuffStatValues2", 76, Kind.Wholes)),
        Of("Tinctures", 24, ("DebuffInterval", 16, Kind.Whole), ("Cooldown", 20, Kind.Whole)),
        Of("MapFragmentMods", 87, ("ModsKeys", 16, Kind.Rows), ("MinAreaLevel", 58, Kind.Whole), ("MapFragmentLimit", 66, Kind.Whole)),
    ];

    /// <summary>The client's own texts: what it says about an attribute is one.</summary>
    public static readonly DatTable ClientStrings = Of("ClientStrings", 52, ("Id", 0, Kind.Text), ("Text", 8, Kind.Text));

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
            result.TryAdd(TextAt(table, data, 4 + row * RowLength + at), row);
        return result;
    }

    static string TextAt(byte[] table, long data, int cell)
    {
        long start = data + BinaryPrimitives.ReadInt64LittleEndian(table.AsSpan(cell)), end = start;
        if (start < data || start >= table.Length) throw new InvalidDataException("it is not laid out as expected");
        while (end + 1 < table.Length && (table[end] | table[end + 1]) != 0) end += 2;
        return Encoding.Unicode.GetString(table, (int)start, (int)(end - start));
    }

    /// <summary>The table with whole rows copied over others, which stay who they are.</summary>
    /// <param name="copies">The row to fill, the id it has to have, and the row to take (null: none).</param>
    /// <param name="identity">The parts of a row that aren't copied.</param>
    /// <param name="lists">Every list of a row: the client turns what is in one into pointers where it stands, so two rows can't share one.</param>
    public byte[] Copy(byte[] table, IEnumerable<(int To, string Id, int? From)> copies, (int At, int Length)[] identity, (int At, int Size)[] lists)
    {
        int rows = Rows(table);
        long data = 4L + (long)rows * RowLength;
        byte[] result = [.. table];
        var added = new MemoryStream();
        foreach (var (to, id, from) in copies)
        {
            if (to < 0 || to >= rows || from is < 0 || from >= rows || TextAt(table, data, 4 + to * RowLength + Columns["Id"].At) != id)
                throw new InvalidDataException("its rows are not those the server started with: restart LocalExile");
            if (from is not { } source) continue;
            var row = result.AsSpan(4 + to * RowLength, RowLength);
            table.AsSpan(4 + source * RowLength, RowLength).CopyTo(row);
            foreach (var (at, length) in identity) table.AsSpan(4 + to * RowLength + at, length).CopyTo(row[at..]);
            foreach (var (at, size) in lists)
            {
                long count = BinaryPrimitives.ReadInt64LittleEndian(row[at..]), start = data + BinaryPrimitives.ReadInt64LittleEndian(row[(at + 8)..]);
                if (count == 0) continue;
                if (count < 0 || count > table.Length / size || start < data || start + count * size > table.Length) throw new InvalidDataException("it is not laid out as expected");
                BinaryPrimitives.WriteInt64LittleEndian(row[(at + 8)..], table.Length + added.Length - data);
                added.Write(table, (int)start, (int)(count * size));
            }
        }
        return [.. result, .. added.ToArray()];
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

    /// <param name="changes">By row and column: long, double, string, long[] or double[]. A row is a long too, -1 for none.</param>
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
                    case Kind.Flag: result.GetBuffer()[cell] = (byte)((long)value == 0 ? 0 : 1); break;
                    case Kind.Short: BinaryPrimitives.WriteUInt16LittleEndian(result.GetBuffer().AsSpan(cell), checked((ushort)(long)value)); break;
                    // A row that names none is filled with 0xFE.
                    case Kind.Row:
                        result.GetBuffer().AsSpan(cell, 16).Fill((byte)((long)value < 0 ? 0xFE : 0));
                        if ((long)value >= 0) BinaryPrimitives.WriteInt64LittleEndian(result.GetBuffer().AsSpan(cell), (long)value);
                        break;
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
