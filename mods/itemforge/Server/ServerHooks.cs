namespace ItemForge;

/// <summary>What the server can only do with this mod's core patch (core-patch/) or in a newer version, looked up by name so the mod also runs
/// without it.</summary>
public static class ServerHooks
{
    delegate IDisposable Register(string owner, string uniqueName, IEnumerable<(string Original, string Foulborn)> pairs,
        IEnumerable<UniqueCatalog.RollRange>? ranges);

    static readonly Register? Foulborn = typeof(MutatedUniqueCatalog)
        .GetMethod("RegisterOverlay", [typeof(string), typeof(string), typeof(IEnumerable<(string, string)>), typeof(IEnumerable<UniqueCatalog.RollRange>)])
        ?.CreateDelegate<Register>();

    /// <summary>Whether Foulborn pairs can change and random modifiers can roll between other numbers.</summary>
    public static bool Patched => Foulborn is not null;

    public const string Missing = "needs Item Forge's core patch, which this LocalExile doesn't have (see the mod's README)";

    /// <summary>Whether the server reads Herald of Doom's numbers from stats, which 0.9.1-beta doesn't yet.</summary>
    public static readonly bool HeraldNumbers = typeof(Game).GetMethod("LoneMessengerHeraldHitMore",
        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) is not null;

    /// <summary>The numbers of keystones the server lets a mod change by name.</summary>
    public static readonly IReadOnlySet<string> KeystoneNumbers = (typeof(Quantities).Assembly.GetType("KeystoneNumbers")?.GetProperty("All")?.GetValue(null)
        as IReadOnlyDictionary<string, double>)?.Keys.ToHashSet(StringComparer.Ordinal) ?? [];

    public static IDisposable? RegisterFoulborn(string owner, ForgedUnique made) =>
        made.Foulborn is { } pairs ? Foulborn?.Invoke(owner, made.Definition.Name, pairs, made.Definition.Ranges) : null;
}
