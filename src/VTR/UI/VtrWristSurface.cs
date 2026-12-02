using System.Drawing;
using System.Drawing.Imaging;
using VTR.Services;

namespace VTR.UI;

/// <summary>
/// 新版暗色科技风 UI 的 VR 手背投射离屏适配器（实现 UI 无关的 <see cref="IVrWristSurface"/>）。
/// 与主窗口共用同一套 <see cref="VtrShellRenderer"/> 与 Hit-Test 路由，支持 FNV-1a 哈希去重，
/// 且以 vrMode=true 渲染（2px 电光青激光悬停描边 + 名册自动折叠为浮层抽屉，保留全宽频道大热区）。
/// </summary>
internal sealed class VtrWristSurface : IVrWristSurface
{
    private readonly ShellState _state;
    private readonly Bitmap _bitmap;
    private readonly VtrGdiPool _pool = new();
    private readonly VrWristFrameBuffer _frameBuffer = new();

    public IReadOnlyList<Hit> LastHits { get; private set; } = [];
    public IReadOnlyList<VtrScrollRegion> LastScrollRegions { get; private set; } = [];
    public int Width => VrWristFrameBuffer.DefaultWidth;
    public int Height => VrWristFrameBuffer.DefaultHeight;

    public VtrWristSurface(ShellState state)
    {
        _state = state;
        _bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
    }

    public bool CaptureRgba(bool force, out byte[] rgbaBuffer)
    {
        // 手背面板默认收起名册抽屉以免挤压频道卡片；不篡改桌面主窗口的停靠状态。
        bool savedRosterOpen = _state.RosterOpen;
        bool savedVrRoster = false;
        // 若用户未主动在手背打开名册，先按手背尺寸渲染；如果用户在主窗口/手背点了名册开关则尊重之
        try
        {
            using var g = Graphics.FromImage(_bitmap);
            var draw = new VtrDraw(g, _pool, _bitmap.Size, 1.0f, _state, vrMode: true);
            VtrShellRenderer.Draw(draw);
            LastHits = draw.Hits;
            LastScrollRegions = draw.ScrollRegions;
            savedVrRoster = _state.RosterOpen;
        }
        finally
        {
            _state.RosterOpen = savedVrRoster == savedRosterOpen ? savedRosterOpen : savedVrRoster;
        }

        return _frameBuffer.ConvertFromBitmap(_bitmap, force, out rgbaBuffer);
    }

    public void Dispose()
    {
        _pool.Dispose();
        _bitmap.Dispose();
    }
}
