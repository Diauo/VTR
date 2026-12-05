using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace VTR.Services;

/// <summary>
/// 战术头像本地磁盘 + 内存二级缓存与 128×128 图像缩放器。
/// 严格保证渲染路径零网络请求、零磁盘阻塞；通过每张位图独立锁保证桌面 UI 线程与 vtr-vr 线程安全并发绘制。
/// </summary>
public sealed class AvatarCacheService : IDisposable
{
    public const int AvatarSize = 128;
    private const int MaxMemoryEntries = 128;
    private const int MaxPlaceholderEntries = 96;
    private static readonly Regex HashPattern = new("^[0-9a-fA-F]{16,64}$", RegexOptions.Compiled);

    private sealed class LockedBitmap(Bitmap image) : IDisposable
    {
        public readonly object Sync = new();
        public Bitmap Image { get; } = image;
        public long LastUsedTicks = Environment.TickCount64;
        public void Dispose() { lock (Sync) Image.Dispose(); }
    }

    private readonly string _cacheDir;
    private readonly ConcurrentDictionary<string, LockedBitmap> _avatars = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LockedBitmap> _placeholders = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public event Action<string>? AvatarLoaded;

    public AvatarCacheService(string? cacheDir = null)
    {
        _cacheDir = cacheDir ?? ResolveDefaultCacheDir();
        try { Directory.CreateDirectory(_cacheDir); } catch { }
    }

    public string CacheDirectory => _cacheDir;

    private static string ResolveDefaultCacheDir()
    {
        try
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "data", "cache", "avatars");
            Directory.CreateDirectory(dir);
            return dir;
        }
        catch
        {
            string fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VTR", "cache", "avatars");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    public static bool IsValidHash(string? hash) =>
        !string.IsNullOrWhiteSpace(hash) && HashPattern.IsMatch(hash.Trim());

    /// <summary>将任意本地图片居中裁方并高质量缩放为 128×128 PNG 字节数组。</summary>
    public static byte[] ResizeTo128Png(byte[] rawBytes)
    {
        if (rawBytes is null || rawBytes.Length == 0)
            throw new ArgumentException("图片数据为空");
        using var srcStream = new MemoryStream(rawBytes, writable: false);
        using var src = Image.FromStream(srcStream, useEmbeddedColorManagement: false, validateImageData: true);
        return ResizeImageTo128Png(src);
    }

    public static byte[] ResizeFileTo128Png(string filePath)
    {
        using var src = Image.FromFile(filePath);
        return ResizeImageTo128Png(src);
    }

    private static byte[] ResizeImageTo128Png(Image src)
    {
        int side = Math.Min(src.Width, src.Height);
        if (side <= 0) throw new InvalidOperationException("无效的图片尺寸");
        int sx = (src.Width - side) / 2;
        int sy = (src.Height - side) / 2;

        using var dst = new Bitmap(AvatarSize, AvatarSize, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(src,
                new Rectangle(0, 0, AvatarSize, AvatarSize),
                new Rectangle(sx, sy, side, side),
                GraphicsUnit.Pixel);
        }
        using var outMs = new MemoryStream();
        dst.Save(outMs, ImageFormat.Png);
        return outMs.ToArray();
    }

    /// <summary>计算与服务端一致的 24 位十六进制内容 Hash。</summary>
    public static string ComputeHash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes))[..24].ToLowerInvariant();

    /// <summary>提取呼号首字母（支持中英文与编号，如 Kestrel-1 -> K1，炎黄 -> 炎）。</summary>
    public static string ExtractInitials(string? callsign)
    {
        if (string.IsNullOrWhiteSpace(callsign)) return "?";
        string s = callsign.Trim();
        char first = s[0];
        if (first > 0x7F)
            return first.ToString();

        // 拉丁呼号：取首字母 + 分隔符后的首字符（或末尾数字），如 "Kestrel-1" -> "K1", "Alpha Two" -> "AT"
        char upperFirst = char.ToUpperInvariant(first);
        for (int i = 1; i < s.Length; i++)
        {
            if (s[i] is '-' or '_' or ' ' or '.' && i + 1 < s.Length && char.IsLetterOrDigit(s[i + 1]))
                return new string([upperFirst, char.ToUpperInvariant(s[i + 1])]);
        }
        if (s.Length >= 2 && char.IsLetterOrDigit(s[1]))
            return new string([upperFirst, char.ToUpperInvariant(s[1])]);
        return upperFirst.ToString();
    }

    /// <summary>立即将本地已下载/刚上传的 PNG 字节写入内存与磁盘缓存。</summary>
    public bool Put(string hash, byte[] imageBytes)
    {
        if (_disposed || !IsValidHash(hash) || imageBytes.Length == 0) return false;
        var bmp = DecodeToOwnedBitmap(imageBytes);
        if (bmp is null) return false;

        try
        {
            string diskPath = Path.Combine(_cacheDir, hash.ToLowerInvariant() + ".png");
            if (!File.Exists(diskPath))
            {
                string tmp = diskPath + "." + Environment.CurrentManagedThreadId + ".tmp";
                File.WriteAllBytes(tmp, imageBytes);
                File.Move(tmp, diskPath, overwrite: true);
            }
        }
        catch { }

        AddOrReplaceAvatar(hash, bmp);
        AvatarLoaded?.Invoke(hash);
        return true;
    }

    /// <summary>仅检查内存缓存是否命中（非阻塞，渲染热路径安全）。</summary>
    public bool HasInMemory(string? hash) =>
        IsValidHash(hash) && _avatars.ContainsKey(hash!);

    /// <summary>
    /// 后台预取头像列表：命中内存跳过；命中本地磁盘直接加载进内存；缺失的走异步下载落盘再进内存。
    /// 绝不阻塞渲染或 UI 线程。
    /// </summary>
    public void Prefetch(
        IEnumerable<string?> hashes,
        Func<string, CancellationToken, Task<byte[]?>> downloader,
        CancellationToken ct = default)
    {
        if (_disposed) return;
        foreach (string? raw in hashes)
        {
            if (!IsValidHash(raw)) continue;
            string hash = raw!.Trim().ToLowerInvariant();
            if (_avatars.ContainsKey(hash)) continue;
            if (!_inFlight.TryAdd(hash, 1)) continue;

            _ = Task.Run(async () =>
            {
                try
                {
                    if (_disposed || ct.IsCancellationRequested) return;
                    string diskPath = Path.Combine(_cacheDir, hash + ".png");
                    if (File.Exists(diskPath))
                    {
                        byte[] diskBytes = await File.ReadAllBytesAsync(diskPath, ct);
                        var bmp = DecodeToOwnedBitmap(diskBytes);
                        if (bmp != null)
                        {
                            AddOrReplaceAvatar(hash, bmp);
                            AvatarLoaded?.Invoke(hash);
                            return;
                        }
                    }

                    byte[]? remote = await downloader(hash, ct);
                    if (remote is { Length: > 0 } && !_disposed)
                        Put(hash, remote);
                }
                catch { }
                finally
                {
                    _inFlight.TryRemove(hash, out _);
                }
            }, ct);
        }
    }

    /// <summary>
    /// 线程安全地在渲染路径中绘制头像（优先内存缓存中的自定义头像，未命中则绘制战术首字母占位图）。
    /// 保证零网络请求、零磁盘 IO。
    /// </summary>
    public void DrawAvatar(Graphics g, RectangleF dest, string? hash, string callsign, Color channelAccent, float alpha = 1f)
    {
        if (_disposed || dest.Width <= 1f || dest.Height <= 1f || alpha <= 0.01f) return;

        LockedBitmap? entry = null;
        if (IsValidHash(hash) && _avatars.TryGetValue(hash!.Trim(), out var found))
        {
            found.LastUsedTicks = Environment.TickCount64;
            entry = found;
        }
        else
        {
            entry = GetOrCreatePlaceholder(callsign, channelAccent);
        }

        if (entry is null) return;
        lock (entry.Sync)
        {
            if (_disposed) return;
            if (alpha >= 0.99f)
            {
                g.DrawImage(entry.Image, dest);
            }
            else
            {
                using var attrs = new ImageAttributes();
                var cm = new ColorMatrix { Matrix33 = Math.Clamp(alpha, 0f, 1f) };
                attrs.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                var dstRect = Rectangle.Round(dest);
                if (dstRect.Width > 0 && dstRect.Height > 0)
                {
                    g.DrawImage(entry.Image, dstRect, 0, 0, entry.Image.Width, entry.Image.Height, GraphicsUnit.Pixel, attrs);
                }
            }
        }
    }

    private LockedBitmap GetOrCreatePlaceholder(string callsign, Color accent)
    {
        string initials = ExtractInitials(callsign);
        string key = $"{initials}|{accent.R:X2}{accent.G:X2}{accent.B:X2}";
        if (_placeholders.TryGetValue(key, out var existing))
        {
            existing.LastUsedTicks = Environment.TickCount64;
            return existing;
        }

        if (_placeholders.Count >= MaxPlaceholderEntries)
            TrimOldest(_placeholders, MaxPlaceholderEntries - 16);

        var created = new LockedBitmap(BuildTacticalPlaceholder(initials, accent));
        if (_placeholders.TryAdd(key, created))
            return created;
        created.Dispose();
        return _placeholders[key];
    }

    /// <summary>生成 128×128 战术默认占位头像（暗色网格 + 频道色角标 + 粗体呼号首字母）。</summary>
    public static Bitmap BuildTacticalPlaceholder(string initials, Color accent)
    {
        var bmp = new Bitmap(AvatarSize, AvatarSize, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.FromArgb(255, 16, 23, 21));

        // 微妙战术经纬网格
        using (var gridPen = new Pen(Color.FromArgb(26, accent.R, accent.G, accent.B), 1f))
        {
            for (int p = 16; p < AvatarSize; p += 16)
            {
                g.DrawLine(gridPen, p, 0, p, AvatarSize);
                g.DrawLine(gridPen, 0, p, AvatarSize, p);
            }
        }

        // 中心暗色战术圆环准星
        using (var ringPen = new Pen(Color.FromArgb(60, accent.R, accent.G, accent.B), 1.5f))
        {
            g.DrawEllipse(ringPen, 18, 18, AvatarSize - 36, AvatarSize - 36);
        }

        // 四角小取景线
        using (var cornerPen = new Pen(Color.FromArgb(165, accent.R, accent.G, accent.B), 2f))
        {
            int c = 12, m = 6, e = AvatarSize - m;
            g.DrawLine(cornerPen, m, m, m + c, m); g.DrawLine(cornerPen, m, m, m, m + c);
            g.DrawLine(cornerPen, e, m, e - c, m); g.DrawLine(cornerPen, e, m, e, m + c);
            g.DrawLine(cornerPen, m, e, m + c, e); g.DrawLine(cornerPen, m, e, m, e - c);
            g.DrawLine(cornerPen, e, e, e - c, e); g.DrawLine(cornerPen, e, e, e, e - c);
        }

        // 呼号首字母
        float fontSize = initials.Length > 1 ? 44f : 52f;
        using var font = new Font("Microsoft YaHei UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fmt = new StringFormat(StringFormatFlags.NoWrap)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        };
        using var shadowBrush = new SolidBrush(Color.FromArgb(170, 0, 0, 0));
        using var fgBrush = new SolidBrush(Color.FromArgb(242, 248, 244));
        g.DrawString(initials, font, shadowBrush, new RectangleF(2, 3, AvatarSize, AvatarSize), fmt);
        g.DrawString(initials, font, fgBrush, new RectangleF(0, 0, AvatarSize, AvatarSize), fmt);

        return bmp;
    }

    private static Bitmap? DecodeToOwnedBitmap(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var raw = Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: true);
            var copy = new Bitmap(AvatarSize, AvatarSize, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(copy);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(raw, new Rectangle(0, 0, AvatarSize, AvatarSize));
            return copy;
        }
        catch
        {
            return null;
        }
    }

    private void AddOrReplaceAvatar(string hash, Bitmap bmp)
    {
        string key = hash.ToLowerInvariant();
        if (_avatars.Count >= MaxMemoryEntries)
            TrimOldest(_avatars, MaxMemoryEntries - 16);
        var wrapped = new LockedBitmap(bmp);
        if (_avatars.TryGetValue(key, out var old))
        {
            _avatars[key] = wrapped;
            old.Dispose();
        }
        else
        {
            _avatars[key] = wrapped;
        }
    }

    private static void TrimOldest(ConcurrentDictionary<string, LockedBitmap> map, int targetCount)
    {
        var oldest = map.ToArray().OrderBy(kv => kv.Value.LastUsedTicks).Take(Math.Max(1, map.Count - targetCount));
        foreach (var kv in oldest)
        {
            if (map.TryRemove(kv.Key, out var removed))
                removed.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var kv in _avatars.ToArray())
            if (_avatars.TryRemove(kv.Key, out var item)) item.Dispose();
        foreach (var kv in _placeholders.ToArray())
            if (_placeholders.TryRemove(kv.Key, out var item)) item.Dispose();
    }
}
