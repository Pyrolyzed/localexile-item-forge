namespace ItemForge;

/// <summary>One of the server's catalogs, which a changed one stands in for.</summary>
sealed class Swap<T>(Func<T?> get, Action<T> set) where T : class
{
    T? _stock, _ours;

    /// <summary>Puts a new one in place, or the game's own when <paramref name="make"/> is null.</summary>
    public void To(Func<T>? make)
    {
        if (get() is not { } now) return;
        if (!ReferenceEquals(now, _ours)) _stock = now;
        if (make is null && ReferenceEquals(now, _stock)) return;
        set(make is null ? _stock! : _ours = make());
        if (make is null) _ours = null;
    }

    /// <summary>One the game made since.</summary>
    public bool New => get() is { } now && !ReferenceEquals(now, _ours);
}
