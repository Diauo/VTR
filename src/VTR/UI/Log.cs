namespace VTR.UI;
// Compatibility sink for service diagnostics. No credentials or raw payloads are logged.
internal static class Log
{
    static readonly object Gate = new();
    const long MaxLogBytes = 5 * 1024 * 1024;
    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);
    public static void Crash(Exception? error) => Write("CRASH", error?.ToString() ?? "Unknown");
    static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                string dir;
                try { dir = Path.Combine(AppContext.BaseDirectory, "logs"); Directory.CreateDirectory(dir); }
                catch (Exception)
                {
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTR", "logs");
                    Directory.CreateDirectory(dir);
                }
                string file = Path.Combine(dir, "vtr-client.log");
                try
                {
                    if (File.Exists(file) && new FileInfo(file).Length > MaxLogBytes)
                        File.Move(file, Path.Combine(dir, "vtr-client.old.log"), overwrite: true);
                }
                catch { }
                File.AppendAllText(file, $"{DateTimeOffset.Now:O} [{Environment.ProcessId}] {level} {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
