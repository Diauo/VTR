using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace VTR.Localization;

/// <summary>
/// 轻量 JSON 多语言包引擎：
/// - 默认内嵌 <c>Resources/lang/zh-CN.json</c>（保证单文件发布零缺词）；
/// - 自动扫描 <c>data/lang/*.json</c>，支持外部直接微调默认文案或投放新语言包；
/// - 运行期调用 <see cref="Load"/> 即可热切换语言，无需重启。
/// </summary>
public static class Loc
{
    public const string DefaultCode = "zh-CN";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, string> Fallback = LoadEmbedded(DefaultCode);
    private static Dictionary<string, string> _active = new(Fallback);
    private static string _currentCode = DefaultCode;

    public static string CurrentCode { get { lock (Gate) return _currentCode; } }
    public static string CurrentDisplayName => T("meta.name");

    public static string ExternalLangDir
    {
        get
        {
            try
            {
                string dir = Path.Combine(AppContext.BaseDirectory, "data", "lang");
                return dir;
            }
            catch
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTR", "data", "lang");
            }
        }
    }

    static Loc()
    {
        Load(DefaultCode);
    }

    /// <summary>加载指定语言包（优先读取 data/lang/{code}.json，叠加在内嵌资源之上）。</summary>
    public static void Load(string? code)
    {
        string target = string.IsNullOrWhiteSpace(code) ? DefaultCode : code.Trim();
        var merged = new Dictionary<string, string>(Fallback, StringComparer.Ordinal);

        if (!string.Equals(target, DefaultCode, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var kv in LoadEmbedded(target)) merged[kv.Key] = kv.Value;
        }

        string extPath = Path.Combine(ExternalLangDir, target + ".json");
        if (File.Exists(extPath))
        {
            foreach (var kv in LoadFromFile(extPath)) merged[kv.Key] = kv.Value;
        }

        lock (Gate)
        {
            _active = merged;
            _currentCode = target;
        }
    }

    /// <summary>发现所有可用语言（内嵌 + data/lang/*.json）。</summary>
    public static (string Code, string Name)[] AvailableLanguages()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [DefaultCode] = Fallback.GetValueOrDefault("meta.name", "简体中文"),
        };

        var asm = typeof(Loc).Assembly;
        const string prefix = "VTR.Lang.";
        const string suffix = ".json";
        foreach (string res in asm.GetManifestResourceNames())
        {
            if (!res.StartsWith(prefix, StringComparison.Ordinal) || !res.EndsWith(suffix, StringComparison.Ordinal)) continue;
            string code = res[prefix.Length..^suffix.Length];
            var dict = LoadEmbedded(code);
            if (dict.Count > 0) found[code] = dict.GetValueOrDefault("meta.name", code);
        }

        try
        {
            string dir = ExternalLangDir;
            if (Directory.Exists(dir))
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
                {
                    string code = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(code)) continue;
                    var dict = LoadFromFile(file);
                    if (dict.Count > 0) found[code] = dict.GetValueOrDefault("meta.name", code);
                }
            }
        }
        catch { }

        return found
            .OrderBy(kv => string.Equals(kv.Key, DefaultCode, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => (kv.Key, kv.Value))
            .ToArray();
    }

    /// <summary>按 key 读取文案，缺失时依次回落到默认语言与 key 本身。</summary>
    public static string T(string key)
    {
        lock (Gate)
        {
            if (_active.TryGetValue(key, out string? v) && v.Length > 0) return v;
            if (Fallback.TryGetValue(key, out string? fb) && fb.Length > 0) return fb;
            return key;
        }
    }

    /// <summary>按 key 读取格式化文案。</summary>
    public static string F(string key, params object?[] args)
    {
        string fmt = T(key);
        try { return string.Format(CultureInfo.CurrentCulture, fmt, args); }
        catch (FormatException) { return fmt; }
    }

    private static Dictionary<string, string> LoadEmbedded(string code)
    {
        try
        {
            var asm = typeof(Loc).Assembly;
            using var stream = asm.GetManifestResourceStream($"VTR.Lang.{code}.json");
            if (stream == null) return new(StringComparer.Ordinal);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return ParseJson(reader.ReadToEnd());
        }
        catch
        {
            return new(StringComparer.Ordinal);
        }
    }

    private static Dictionary<string, string> LoadFromFile(string path)
    {
        try { return ParseJson(File.ReadAllText(path, Encoding.UTF8)); }
        catch { return new(StringComparer.Ordinal); }
    }

    private static Dictionary<string, string> ParseJson(string json)
    {
        var opts = new JsonSerializerOptions
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(json, opts);
        return raw != null ? new Dictionary<string, string>(raw, StringComparer.Ordinal) : new(StringComparer.Ordinal);
    }
}
