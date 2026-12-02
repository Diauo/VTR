using System.Security.Cryptography;

namespace VTR.Services;

/// <summary>Shared by all broadcast players using the same on-disk cache.</summary>
public static class BgmCache
{
    private static readonly Dictionary<string, int> Protected = new(StringComparer.OrdinalIgnoreCase);
    public static readonly object Gate = new();
    public static void Protect(string hash) { lock (Gate) Protected[hash] = Protected.GetValueOrDefault(hash) + 1; }
    public static void Release(string hash)
    {
        lock (Gate) { if (Protected.TryGetValue(hash, out var n) && n > 1) Protected[hash] = n - 1; else Protected.Remove(hash); }
    }
    public static bool ValidHash(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);
    public static bool Verify(string path, string hash, long size)
    {
        using var stream = File.OpenRead(path);
        return stream.Length == size && Convert.ToHexString(SHA256.HashData(stream)).Equals(hash, StringComparison.OrdinalIgnoreCase);
    }
    public static IReadOnlyList<FileInfo> EvictionOrder(IEnumerable<FileInfo> files, ISet<string> protectedNames) =>
        files.Where(f => !protectedNames.Contains(f.Name) && f.Extension != ".part")
            .OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
    public static (long Bytes, string? Reason) Trim(string directory, long limit)
    {
        lock (Gate)
        {
            var files = new DirectoryInfo(directory).GetFiles();
            var staleCutoff = DateTime.UtcNow.AddHours(-1);
            long total = 0;
            foreach (var f in files)
            {
                if (f.Extension == ".part" && f.LastWriteTimeUtc < staleCutoff)
                {
                    try { f.Delete(); continue; } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
                try { total += f.Length; } catch (IOException) { }
            }
            if (total <= limit) return (total, null);
            foreach (var file in EvictionOrder(files, Protected.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)))
            {
                if (total <= limit) break;
                try { var size = file.Length; file.Delete(); total -= size; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return (total, total > limit ? "当前曲库 / 正在播放 / 下载中的文件受保护，或文件暂时无法删除" : null);
        }
    }
}
