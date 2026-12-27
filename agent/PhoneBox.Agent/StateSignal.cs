namespace PhoneBox.Agent;

/// <summary>
/// "Something the phone shows has just changed": a successful control action pokes every live stream so its new
/// state is sent immediately rather than waiting for the next one-second tick.
/// </summary>
public static class StateSignal
{
    private static long _version;
    public static long Version => Interlocked.Read(ref _version);
    public static event Action? Changed;

    public static void Poke()
    {
        Interlocked.Increment(ref _version);
        var handlers = Changed;
        if (handlers is null) return;
        foreach (var h in handlers.GetInvocationList().Cast<Action>())
            try { h(); } catch { }
    }
}
