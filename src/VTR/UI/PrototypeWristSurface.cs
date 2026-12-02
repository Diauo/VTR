using System.Drawing;
using System.Drawing.Imaging;
using VTR.Services;

namespace VTR.UI;

/// <summary>
/// 当前临时草稿桌面 UI（PrototypeScene + ShellState）的手背投射适配器。
/// 实现 UI 无关的 <see cref="IVrWristSurface"/> 接口，使底层 <see cref="VrOverlayController"/> 与
/// <see cref="VrWristFrameBuffer"/> 完全不依赖草稿 UI；未来推翻替换桌面 UI 时，
/// 可直接删除本类并切换为 <see cref="WindowWristSurface"/> 或新 UI 自己的 <see cref="IVrWristSurface"/> 实现。
/// </summary>
internal sealed class PrototypeWristSurface : IVrWristSurface
{
    private readonly ShellState _state;
    private readonly Bitmap _bitmap;
    private readonly VrWristFrameBuffer _frameBuffer = new();

    public IReadOnlyList<Hit> LastHits { get; private set; } = [];
    public int Width => VrWristFrameBuffer.DefaultWidth;
    public int Height => VrWristFrameBuffer.DefaultHeight;

    public PrototypeWristSurface(ShellState state)
    {
        _state = state;
        _bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
    }

    public bool CaptureRgba(bool force, out byte[] rgbaBuffer)
    {
        // 保护桌面窗口的频道拖拽行矩形，避免离屏绘制 1120×760 覆盖主窗口 DPI 布局缓存。
        var savedRects = _state.ChannelRects.Count > 0
            ? new List<(string Id, string Kind, float Top, float Bottom)>(_state.ChannelRects)
            : null;
        int savedChanScroll = _state.ChannelScroll;
        int savedMemberScroll = _state.MemberScroll;
        int savedRosterScroll = _state.RosterScroll;

        try
        {
            using var g = Graphics.FromImage(_bitmap);
            using var canvas = new GdiCanvas(g);
            using var scene = new Scene(canvas, _bitmap.Size, 1.0f, _state);
            PrototypeScene.Draw(scene, _state);
            LastHits = scene.Hits;
        }
        finally
        {
            _state.ChannelRects.Clear();
            if (savedRects is not null) _state.ChannelRects.AddRange(savedRects);
            _state.ChannelScroll = savedChanScroll;
            _state.MemberScroll = savedMemberScroll;
            _state.RosterScroll = savedRosterScroll;
        }

        return _frameBuffer.ConvertFromBitmap(_bitmap, force, out rgbaBuffer);
    }

    public void Dispose()
    {
        _bitmap.Dispose();
    }
}
