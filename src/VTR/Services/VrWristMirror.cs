using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace VTR.Services;

/// <summary>
/// 手背短距射线向桌面 UI 发送的归一化相对坐标交互事件（完全不耦合任何桌面 UI 控件或布局类型）。
/// 任意桌面 UI（WinForms / WPF / WebView2 / Avalonia）只需把 [0..1]×[0..1] 映射到自身客户区坐标即可响应交互。
/// </summary>
public readonly record struct VrWristPointerEvent(
    bool Active,
    float U,
    float VTopOrigin,
    bool TriggerDown,
    bool GripDown,
    string RayHand,
    float ScrollY = 0f)
{
    public static readonly VrWristPointerEvent Inactive = new(false, 0f, 0f, false, false, "", 0f);

    /// <summary>将归一化相对坐标 [0..1]×[0..1] 转换为指定画布/窗口客户区像素坐标。</summary>
    public (float X, float Y) ToPixel(int width, int height) =>
        (Math.Clamp(U, 0f, 1f) * Math.Max(1, width),
         Math.Clamp(VTopOrigin, 0f, 1f) * Math.Max(1, height));
}

/// <summary>
/// 手背投射（handle_wrist）帧源抽象。
/// 底层 VR 覆层只消费此接口输出的 RGBA 像素帧与尺寸，彻底不感知桌面 UI 的实现框架。
/// </summary>
public interface IVrWristSurface : IDisposable
{
    int Width { get; }
    int Height { get; }

    /// <summary>
    /// 抓取最新一帧桌面 UI 图像（RGBA 32bpp 紧凑排列）。
    /// 当内容与上一帧完全一致且 force=false 时返回 false，跳过 GPU 上传。
    /// </summary>
    bool CaptureRgba(bool force, out byte[] rgbaBuffer);
}

/// <summary>
/// 可复用的 BGRA Bitmap → 紧凑 RGBA 缓冲转换器（带 FNV-1a 帧哈希去重，静态画面 0 GPU 上传）。
/// </summary>
public sealed class VrWristFrameBuffer
{
    public const int DefaultWidth = 1120;
    public const int DefaultHeight = 760;

    private byte[] _rgba = [];
    private int _width;
    private int _height;
    private ulong _lastFrameHash;
    private bool _hasRendered;

    public int Width => _width;
    public int Height => _height;

    /// <summary>把任意尺寸的 32bpp ARGB/PBGRA Bitmap 转换为紧凑 RGBA 缓冲并执行哈希去重。</summary>
    public unsafe bool ConvertFromBitmap(Bitmap bitmap, bool force, out byte[] rgbaBuffer)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        int expected = w * h * 4;
        if (w <= 0 || h <= 0)
        {
            rgbaBuffer = _rgba;
            return false;
        }

        bool sizeChanged = w != _width || h != _height || _rgba.Length != expected;
        if (sizeChanged)
        {
            _rgba = new byte[expected];
            _width = w;
            _height = h;
            _hasRendered = false;
        }

        rgbaBuffer = _rgba;
        var rect = new Rectangle(0, 0, w, h);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        ulong hash = 14695981039346656037UL;
        try
        {
            int srcStride = data.Stride;
            int dstStride = w * 4;
            byte* srcBase = (byte*)data.Scan0;

            fixed (byte* dstBase = _rgba)
            {
                for (int y = 0; y < h; y++)
                {
                    byte* s = srcBase + y * srcStride;
                    byte* d = dstBase + y * dstStride;
                    ulong rowAcc = 0;
                    for (int x = 0; x < w; x++)
                    {
                        byte r = s[2];
                        byte g = s[1];
                        byte b = s[0];
                        byte a = s[3];
                        d[0] = r;
                        d[1] = g;
                        d[2] = b;
                        d[3] = a;
                        rowAcc = (rowAcc * 1315423911UL) ^ ((uint)r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24));
                        s += 4;
                        d += 4;
                    }
                    hash = (hash ^ rowAcc) * 1099511628211UL;
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        if (!force && _hasRendered && hash == _lastFrameHash)
            return false;

        _lastFrameHash = hash;
        _hasRendered = true;
        return true;
    }
}

/// <summary>
/// 通用窗口级手背抓帧实现（基于 Win32 PrintWindow，零 UI 框架依赖）。
/// 适用于后续任何桌面 UI 重构（WPF / WebView2 / Avalonia / WinUI / 新版 WinForms）：
/// 只需传入窗口句柄获取委托即可完成窗口客户区抓帧，并配合 <see cref="VrWristPointerEvent"/> 的相对坐标实现交互。
/// </summary>
public sealed class WindowWristSurface : IVrWristSurface
{
    private const uint PwClientOnly = 0x00000001;
    private const uint PwRenderFullContent = 0x00000002;

    private readonly Func<IntPtr> _hwndProvider;
    private readonly VrWristFrameBuffer _buffer = new();
    private Bitmap? _bitmap;

    public int Width => _bitmap?.Width ?? 0;
    public int Height => _bitmap?.Height ?? 0;

    public WindowWristSurface(Func<IntPtr> hwndProvider)
    {
        _hwndProvider = hwndProvider;
    }

    public bool CaptureRgba(bool force, out byte[] rgbaBuffer)
    {
        rgbaBuffer = [];
        IntPtr hwnd = _hwndProvider();
        if (hwnd == IntPtr.Zero || IsIconic(hwnd)) return false;
        if (!GetClientRect(hwnd, out var rc)) return false;

        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;
        if (w <= 0 || h <= 0) return false;

        if (_bitmap is null || _bitmap.Width != w || _bitmap.Height != h)
        {
            _bitmap?.Dispose();
            _bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        }

        bool captured;
        using (var g = Graphics.FromImage(_bitmap))
        {
            IntPtr hdc = g.GetHdc();
            try
            {
                captured = PrintWindow(hwnd, hdc, PwClientOnly | PwRenderFullContent)
                    || PrintWindow(hwnd, hdc, PwClientOnly);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }

        if (!captured) return false;
        return _buffer.ConvertFromBitmap(_bitmap, force, out rgbaBuffer);
    }

    public void Dispose()
    {
        _bitmap?.Dispose();
        _bitmap = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);
}
