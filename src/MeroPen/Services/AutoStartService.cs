using Microsoft.Win32;

namespace MeroPen.Services;

/// <summary>
/// Optional "start MeroPen with Windows" support. Writes the per-user Run key
/// (HKCU\Software\Microsoft\Windows\CurrentVersion\Run), so it never needs admin rights.
/// Off unless the user ticks the tray menu item.
/// </summary>
public static class AutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MeroPen";

    public static bool IsSupported => OperatingSystem.IsWindows();

    public static string? QuotedExecutablePath
    {
        get
        {
            var path = Environment.ProcessPath;
            return string.IsNullOrEmpty(path) ? null : "\"" + path + "\"";
        }
    }

    public static string? CurrentValue()
    {
        if (!IsSupported)
            return null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(ValueName) as string;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsEnabled()
    {
        var value = CurrentValue();
        return !string.IsNullOrWhiteSpace(value);
    }

    public static bool SetEnabled(bool enabled)
    {
        if (!IsSupported)
            return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
            if (key is null)
                return false;
            if (enabled)
            {
                var quoted = QuotedExecutablePath;
                if (quoted is null)
                    return false;
                key.SetValue(ValueName, quoted, RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, false);
            }

            return true;
        }
        catch (Exception ex)
        {
            ErrorLog.Write("autostart", ex);
            return false;
        }
    }

    /// <summary>
    /// If auto-start is on but the value points at an old location (the user moved or
    /// renamed MeroPen.exe), rewrite it so the next sign-in still starts the app.
    /// </summary>
    public static void RepairIfEnabled()
    {
        if (!IsSupported)
            return;
        var current = CurrentValue();
        var quoted = QuotedExecutablePath;
        if (string.IsNullOrWhiteSpace(current) || quoted is null)
            return;
        if (string.Equals(current.Trim(), quoted, StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key is null)
                return;
            key.SetValue(ValueName, quoted, RegistryValueKind.String);
            DebugLog.Write($"[app] autostart path repaired -> {quoted}");
        }
        catch (Exception ex)
        {
            ErrorLog.Write("autostart", ex);
        }
    }
}
