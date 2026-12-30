using System.Diagnostics;

namespace MeroPen.Services;

/// <summary>
/// Lightweight performance marks ([perf] lines in the debug log). Only active when
/// MEROPEN_DEBUG=1; in normal runs every method returns immediately.
/// </summary>
public static class PerfLog
{
    private static long _mainTicks;
    private static readonly HashSet<string> _startupMarked = new();

    public static bool Enabled => DebugLog.Enabled;

    /// <summary>Call first thing in Main: reference point for the startup metric.</summary>
    public static void Start()
    {
        _mainTicks = Stopwatch.GetTimestamp();
    }

    public static void MarkStartup(string name)
    {
        if (!DebugLog.Enabled || !_startupMarked.Add(name))
            return;
        var ms = (Stopwatch.GetTimestamp() - _mainTicks) * 1000.0 / Stopwatch.Frequency;
        DebugLog.Write($"[perf] startup_to_{name}_ms={ms:0.0}");
    }

    public static void Elapsed(string name, long startTicks)
    {
        if (!DebugLog.Enabled || startTicks == 0)
            return;
        var ms = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;
        DebugLog.Write($"[perf] {name}={ms:0.0}");
    }

    public static void Memory(string label)
    {
        if (!DebugLog.Enabled)
            return;
        try
        {
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            var workingSet = process.WorkingSet64 / (1024.0 * 1024.0);
            var privateBytes = process.PrivateMemorySize64 / (1024.0 * 1024.0);
            var managed = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
            DebugLog.Write($"[perf] {label} workingSetMb={workingSet:0.0} privateMb={privateBytes:0.0} managedMb={managed:0.0}");
        }
        catch
        {
            // Metrics must never affect the app.
        }
    }
}
