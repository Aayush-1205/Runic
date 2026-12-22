namespace Runic.Platform.Win32.Diagnostics;

/// <summary>
/// Process-wide synchronous fault reporting hook for native Win32 callbacks
/// ([UnmanagedCallersOnly] WndProc, SetWinEventHook, WH_MOUSE_LL, EnumDisplayMonitors).
/// Managed exceptions must NEVER escape an [UnmanagedCallersOnly] boundary because
/// .NET aborts the process immediately without firing DispatcherUnhandledException.
/// </summary>
public static class NativeFaultLog
{
    private static Action<string, string, Exception?>? s_sink;

    public static void RegisterSink(Action<string, string, Exception?>? sink) =>
        Volatile.Write(ref s_sink, sink);

    public static void Report(string stage, string message, Exception? exception = null)
    {
        Action<string, string, Exception?>? sink = Volatile.Read(ref s_sink);
        if (sink is null)
        {
            return;
        }

        try
        {
            sink(stage, message, exception);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Never allow logging failures to escape back across a native callback boundary.
        }
    }
}
