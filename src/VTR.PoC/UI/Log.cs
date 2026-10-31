using System.Text;

namespace VTR.UI;

/// <summary>极简日志：写文件 + 抛事件给界面。绝不写完整 Token。</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static readonly string FilePath =
        Path.Combine(AppContext.BaseDirectory, "vtr.log");

    public static event Action<string>? Line;

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERR ", msg);

    public static void Crash(Exception? ex)
    {
        Write("CRASH", ex?.ToString() ?? "unknown exception");
    }

    public static string Redact(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        // JWT 形态：a.b.c —— 只留前 8 位
        var parts = s.Split('.');
        if (parts.Length == 3 && s.Length > 40)
            return parts[0].Substring(0, Math.Min(8, parts[0].Length)) + "…(token)";
        return s;
    }

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}";
        lock (Gate)
        {
            try { File.AppendAllText(FilePath, line + Environment.NewLine, Encoding.UTF8); } catch { }
        }
        Line?.Invoke(line);
    }
}
