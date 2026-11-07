namespace VTR.UI;
// Compatibility sink for service diagnostics. No credentials or raw payloads are logged.
internal static class Log
{
    static readonly object Gate = new();
    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);
    public static void Crash(Exception? error) => Write("CRASH", error?.GetType().Name ?? "Unknown");
    static void Write(string level, string message)
    {
        try { lock (Gate) File.AppendAllText(Path.Combine(Path.GetTempPath(), "vtr-client.log"), $"{DateTimeOffset.Now:O} {level} {message}{Environment.NewLine}"); } catch { }
    }
}
