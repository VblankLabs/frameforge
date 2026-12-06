using System.Text;

namespace FrameForge.Core.Diagnostics;

/// <summary>
/// Thread-safe rolling file logger storing logs in %LocalAppData%/FrameForge/logs/.
/// Automatically prunes log files older than 14 days.
/// </summary>
public static class AppLogger
{
    private static readonly object Gate = new();
    private static string? _logDir;

    public static string LogDirectory
    {
        get
        {
            if (_logDir is not null) return _logDir;
            _logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FrameForge",
                "logs");
            Directory.CreateDirectory(_logDir);
            return _logDir;
        }
    }

    public static string CurrentLogPath =>
        Path.Combine(LogDirectory, $"frameforge-{DateTime.Now:yyyyMMdd}.log");

    public static void Initialize()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-14);
            foreach (var file in Directory.GetFiles(LogDirectory, "frameforge-*.log"))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    try { File.Delete(file); } catch { }
                }
            }
            Info($"FrameForge started (OS={Environment.OSVersion}, .NET={Environment.Version}, x64={Environment.Is64BitProcess})");
        }
        catch { }
    }

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message) => Write("WARN", message, null);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            var sb = new StringBuilder();
            sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] [").Append(level).Append("] ").AppendLine(message);
            if (ex is not null)
                sb.AppendLine(ex.ToString());

            lock (Gate)
            {
                File.AppendAllText(CurrentLogPath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Never throw from logger
        }
    }
}
