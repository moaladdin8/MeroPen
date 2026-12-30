using System.Text;

namespace MeroPen.Services;

/// <summary>
/// Persistent crash/error log at %AppData%\MeroPen\error.log. Always on (unlike DebugLog),
/// because a failure the user cannot see is a failure we cannot fix. Logging itself never
/// throws.
/// </summary>
public static class ErrorLog
{
    private const long MaxLogBytes = 1024 * 1024;

    public static string LogPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MeroPen", "error.log");

    public static void Write(string context, Exception ex) => Write(context, ex.ToString());

    public static void Write(string context, string details)
    {
        try
        {
            var path = LogPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            // Keep the log from growing without bound if something fails in a loop.
            var info = new FileInfo(path);
            if (info.Exists && info.Length > MaxLogBytes)
                File.Delete(path);

            var entry = new StringBuilder()
                .Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("] ")
                .Append(context).AppendLine()
                .AppendLine(details)
                .AppendLine("------------------------------------------------------------")
                .ToString();
            File.AppendAllText(path, entry);
            var firstLine = details.Split('\n')[0].Trim();
            DebugLog.Write($"[error] {context}: {firstLine}");
        }
        catch
        {
            // Error logging must never take the app down.
        }
    }

    public static void Clear()
    {
        try
        {
            if (File.Exists(LogPath))
                File.Delete(LogPath);
        }
        catch
        {
            // Ignore.
        }
    }
}
