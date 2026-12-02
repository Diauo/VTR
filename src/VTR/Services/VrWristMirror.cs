using System.Drawing;
using System.Drawing.Imaging;
using VTR.UI;

namespace VTR.Services;

/// <summary>
/// 手背通用 UI（handle_wrist）离屏镜像渲染器（运行于 UI 线程）。
/// 直接复用现有桌面端 PrototypeScene.Draw + GdiCanvas 绘制当前 ShellState，
/// 无需脆弱的 Win32 抓窗（桌面窗口被 VRChat 遮挡或最小化时依然正常更新），
/// 同时保留本帧的逻辑 Hit 列表，为里程碑 3 的短距射线点击做好 1:1 坐标映射准备。
/// </summary>
public sealed class VrWristMirror : IDisposable
{
    public const int RenderWidth = 1120;
    public const int RenderHeight = 760;

    private readonly Bitmap _bitmap;
    private readonly byte[] _rgba;
    private ulong _lastFrameHash;
    private bool _hasRendered;

    /// <summary>最近一次手背离屏绘制的命中区列表（逻辑尺寸 1120×760），供里程碑 3 射线点击映射。</summary>
    public IReadOnlyList<Hit> LastHits { get; private set; } = [];

    public int Width => RenderWidth;
    public int Height => RenderHeight;

    public VrWristMirror()
    {
        _bitmap = new Bitmap(RenderWidth, RenderHeight, PixelFormat.Format32bppArgb);
        _rgba = new byte[RenderWidth * RenderHeight * 4];
    }

    /// <summary>
    /// 在 UI 线程离屏绘制当前桌面 UI（激光束与落点光斑由 OpenVR 独立覆层以 100Hz 渲染，此处不再绘低帧率光标）。
    /// 若画面与上一帧完全一致且 force=false，返回 false（跳过上传，静态时 0 GPU 开销）。
    /// </summary>
    public bool Capture(ShellState state, bool force, out byte[] rgbaBuffer)
    {
        rgbaBuffer = _rgba;

        // 保护桌面窗口的频道拖拽行矩形，避免离屏绘制 1120×760 覆盖主窗口 DPI 布局缓存。
        var savedRects = state.ChannelRects.Count > 0
            ? new List<(string Id, string Kind, float Top, float Bottom)>(state.ChannelRects)
            : null;
        int savedChanScroll = state.ChannelScroll;
        int savedMemberScroll = state.MemberScroll;
        int savedRosterScroll = state.RosterScroll;

        try
        {
            using var g = Graphics.FromImage(_bitmap);
            using var canvas = new GdiCanvas(g);
            using var scene = new Scene(canvas, _bitmap.Size, 1.0f, state);
            PrototypeScene.Draw(scene, state);
            LastHits = scene.Hits;
        }
        finally
        {
            state.ChannelRects.Clear();
            if (savedRects is not null) state.ChannelRects.AddRange(savedRects);
            state.ChannelScroll = savedChanScroll;
            state.MemberScroll = savedMemberScroll;
            state.RosterScroll = savedRosterScroll;
        }

        ulong hash = ConvertBgraToRgbaAndHash();
        if (!force && _hasRendered && hash == _lastFrameHash)
            return false;

        _lastFrameHash = hash;
        _hasRendered = true;
        return true;
    }

    private unsafe ulong ConvertBgraToRgbaAndHash()
    {
        var rect = new Rectangle(0, 0, RenderWidth, RenderHeight);
        var data = _bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        ulong hash = 14695981039346656037UL;
        try
        {
            int w = RenderWidth;
            int h = RenderHeight;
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
            _bitmap.UnlockBits(data);
        }
        return hash;
    }

    public void Dispose()
    {
        _bitmap.Dispose();
    }
}
