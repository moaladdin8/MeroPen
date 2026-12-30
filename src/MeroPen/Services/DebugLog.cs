using System.IO;

namespace MeroPen.Services;

/// <summary>
/// Lightweight opt-in diagnostics. Set MEROPEN_DEBUG=1 to append trace lines to
/// %TEMP%\meropen-debug.log. Disabled by default so normal runs do no I/O.
/// </summary>
public static class DebugLog
{
    private static readonly HashSet<string> FiredFaults = new();

    public static bool Enabled { get; } =
        string.Equals(Environment.GetEnvironmentVariable("MEROPEN_DEBUG"), "1", StringComparison.Ordinal);

    private static readonly string LogPath =
        Path.Combine(Path.GetTempPath(), "meropen-debug.log");

    public static void Write(string message)
    {
        if (!Enabled)
            return;
        try
        {
            File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // Diagnostics must never affect the app.
        }
    }

    /// <summary>
    /// Acceptance-test hook for the crash guard: with MEROPEN_DEBUG=1 and
    /// MEROPEN_DEBUG_THROW=&lt;name&gt;, the named fault throws once so the error pipeline can
    /// be exercised on the Release build. Never throws in a normal run.
    /// </summary>
    public static void MaybeThrowFault(string fault)
    {
        if (!Enabled)
            return;
        if (!string.Equals(Environment.GetEnvironmentVariable("MEROPEN_DEBUG_THROW"), fault, StringComparison.OrdinalIgnoreCase))
            return;
        lock (FiredFaults)
        {
            if (!FiredFaults.Add(fault))
                return;
        }
        throw new InvalidOperationException($"Simulated failure '{fault}' (MEROPEN_DEBUG_THROW acceptance-test hook).");
    }
}
