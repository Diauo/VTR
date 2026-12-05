using System.Drawing;
using System.Drawing.Drawing2D;

namespace VTR.UI;

/// <summary>
/// 预加载并缓存内嵌应用图标（5 态托盘 .ico + 512px PNG 徽标），
/// 严禁在帧循环或状态切换时反复从磁盘/流创建 GDI 句柄。
/// </summary>
public static class VtrAssets
{
    private static readonly object Gate = new();
    private static Bitmap? _appLogo512;
    private static bool _logoLoaded;

    private static Icon? _icoApp;
    private static Icon? _icoTx;
    private static Icon? _icoBroadcast;
    private static Icon? _icoMute;
    private static Icon? _icoOffline;
    private static bool _iconsLoaded;

    public static Bitmap? AppLogo
    {
        get
        {
            lock (Gate)
            {
                if (_logoLoaded) return _appLogo512;
                _logoLoaded = true;
                _appLogo512 = LoadEmbeddedBitmap("VTR.Icons.vtr_app_512.png");
                return _appLogo512;
            }
        }
    }

    public static Icon? IconApp { get { EnsureIcons(); return _icoApp; } }
    public static Icon? IconTx { get { EnsureIcons(); return _icoTx; } }
    public static Icon? IconBroadcast { get { EnsureIcons(); return _icoBroadcast; } }
    public static Icon? IconMute { get { EnsureIcons(); return _icoMute; } }
    public static Icon? IconOffline { get { EnsureIcons(); return _icoOffline; } }

    /// <summary>将应用图标高质量绘制到目标逻辑矩形内（支持高 DPI 缩放）。</summary>
    public static void DrawAppLogo(VtrDraw d, RectangleF rect)
    {
        var bmp = AppLogo;
        if (bmp != null)
        {
            var prevInterp = d.Graphics.InterpolationMode;
            d.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            // VtrDraw.Graphics 已设置 ScaleTransform(scale, scale)，直接传入逻辑坐标即可
            d.Graphics.DrawImage(bmp, rect);
            d.Graphics.InterpolationMode = prevInterp;
            return;
        }
        // 回退矢量徽标（无嵌入资源时仍可清晰渲染）
        d.FillChamfer(rect, MathF.Min(6f, rect.Width * 0.2f), VtrTheme.Accent);
        d.Text("VTR", rect, MathF.Max(10f, rect.Height * 0.42f), VtrTheme.DarkInk, bold: true, mono: true, align: StringAlignment.Center);
    }

    private static void EnsureIcons()
    {
        lock (Gate)
        {
            if (_iconsLoaded) return;
            _iconsLoaded = true;
            _icoApp = LoadEmbeddedIcon("VTR.Icons.vtr_app.ico");
            _icoTx = LoadEmbeddedIcon("VTR.Icons.vtr_tray_tx.ico") ?? _icoApp;
            _icoBroadcast = LoadEmbeddedIcon("VTR.Icons.vtr_tray_broadcast.ico") ?? _icoApp;
            _icoMute = LoadEmbeddedIcon("VTR.Icons.vtr_tray_mute.ico") ?? _icoApp;
            _icoOffline = LoadEmbeddedIcon("VTR.Icons.vtr_tray_offline.ico") ?? _icoApp;
        }
    }

    private static Bitmap? LoadEmbeddedBitmap(string resourceName)
    {
        try
        {
            using var s = typeof(VtrAssets).Assembly.GetManifestResourceStream(resourceName);
            if (s == null) return null;
            using var raw = new Bitmap(s);
            return new Bitmap(raw); // 解耦底层流生命周期
        }
        catch { return null; }
    }

    private static Icon? LoadEmbeddedIcon(string resourceName)
    {
        try
        {
            using var s = typeof(VtrAssets).Assembly.GetManifestResourceStream(resourceName);
            if (s == null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            ms.Position = 0;
            return new Icon(ms);
        }
        catch { return null; }
    }

    public static void DisposeAll()
    {
        lock (Gate)
        {
            _appLogo512?.Dispose(); _appLogo512 = null; _logoLoaded = false;
            DisposeDistinct(_icoApp, _icoTx, _icoBroadcast, _icoMute, _icoOffline);
            _icoApp = _icoTx = _icoBroadcast = _icoMute = _icoOffline = null;
            _iconsLoaded = false;
        }
    }

    private static void DisposeDistinct(params Icon?[] icons)
    {
        var seen = new HashSet<Icon>(ReferenceEqualityComparer.Instance);
        foreach (var ic in icons)
            if (ic != null && seen.Add(ic)) ic.Dispose();
    }
}
