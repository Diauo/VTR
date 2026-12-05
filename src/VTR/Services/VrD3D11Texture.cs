using System.Runtime.InteropServices;
using Valve.VR;

namespace VTR.Services;

/// <summary>
/// 共享 D3D11 设备上下文（零第三方依赖，直接调用 Windows 内置 d3d11.dll）。
/// 供头显 HUD（handle_comms）与手背面板（handle_wrist）共用单个 ID3D11Device/Context。
/// 生命周期约束：必须在 vtr-vr 单线程上创建、使用与释放。
/// </summary>
public sealed unsafe class VrD3D11Device : IDisposable
{
    private const uint D3D_DRIVER_TYPE_HARDWARE = 1;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_SDK_VERSION = 7;

    internal const uint DXGI_FORMAT_R8G8B8A8_UNORM = 28;
    internal const uint D3D11_USAGE_DEFAULT = 0;
    internal const uint D3D11_BIND_SHADER_RESOURCE = 0x08;
    internal const uint D3D11_BIND_RENDER_TARGET = 0x20;

    // 经 Windows SDK 10.0.22621.0 d3d11.h 核实的 COM vtable 索引
    internal const int VtblRelease = 2;
    internal const int VtblDeviceCreateTexture2D = 5;
    internal const int VtblContextUpdateSubresource = 48;
    internal const int VtblContextFlush = 111;

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        uint driverType,
        IntPtr software,
        uint flags,
        uint* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out uint pFeatureLevel,
        out IntPtr ppImmediateContext);

    private IntPtr _device;
    private IntPtr _context;
    private bool _initAttempted;

    internal IntPtr DevicePtr => _device;
    internal IntPtr ContextPtr => _context;
    public bool IsReady => _device != IntPtr.Zero && _context != IntPtr.Zero;
    public string LastError { get; private set; } = "";

    public bool EnsureReady()
    {
        if (IsReady) return true;
        if (_initAttempted) return false;
        _initAttempted = true;

        try
        {
            uint* levels = stackalloc uint[3] { 0xb000u, 0xa100u, 0xa000u }; // 11_0, 10_1, 10_0
            int hr = D3D11CreateDevice(
                IntPtr.Zero,
                D3D_DRIVER_TYPE_HARDWARE,
                IntPtr.Zero,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                levels,
                3,
                D3D11_SDK_VERSION,
                out _device,
                out _,
                out _context);

            if (hr < 0 || _device == IntPtr.Zero || _context == IntPtr.Zero)
            {
                LastError = $"D3D11CreateDevice failed: 0x{hr:X8}";
                ReleaseCom(ref _context);
                ReleaseCom(ref _device);
                return false;
            }
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = "D3D11 初始化异常: " + ex.Message;
            ReleaseCom(ref _context);
            ReleaseCom(ref _device);
            return false;
        }
    }

    internal static void ReleaseCom(ref IntPtr comPtr)
    {
        IntPtr p = Interlocked.Exchange(ref comPtr, IntPtr.Zero);
        if (p == IntPtr.Zero) return;
        try
        {
            var vtbl = *(void***)p;
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[VtblRelease];
            release(p);
        }
        catch { }
    }

    public void Dispose()
    {
        ReleaseCom(ref _context);
        ReleaseCom(ref _device);
        _initAttempted = false;
    }
}

/// <summary>
/// 单块覆层的双缓冲乒乓 GPU 纹理表面（UpdateSubresource + Flush + SetOverlayTexture）。
/// 规避 SteamVR SetOverlayRaw 高频更新导致的闪烁与冻结，同时零第三方依赖。
/// </summary>
public sealed unsafe class VrD3D11OverlaySurface : IDisposable
{
    private readonly VrD3D11Device _sharedDevice;
    private readonly bool _ownsDevice;
    private readonly IntPtr[] _textures = new IntPtr[2];
    private int _slot;
    private int _width;
    private int _height;

    public bool IsReady => _sharedDevice.IsReady;
    public string LastError { get; private set; } = "";

    public VrD3D11OverlaySurface(VrD3D11Device? sharedDevice = null)
    {
        if (sharedDevice is not null)
        {
            _sharedDevice = sharedDevice;
            _ownsDevice = false;
        }
        else
        {
            _sharedDevice = new VrD3D11Device();
            _ownsDevice = true;
        }
    }

    public bool EnsureDevice()
    {
        bool ok = _sharedDevice.EnsureReady();
        if (!ok) LastError = _sharedDevice.LastError;
        return ok;
    }

    /// <summary>
    /// 将紧凑 RGBA 像素缓冲上传至后台乒乓 GPU 纹理并 Flush，返回可直接交给 SetOverlayTexture 的 Texture_t。
    /// </summary>
    public bool UploadRgba(IntPtr rgbaPtr, int width, int height, out Texture_t texture)
    {
        texture = default;
        if (rgbaPtr == IntPtr.Zero || width <= 0 || height <= 0) return false;
        if (!EnsureDevice()) return false;
        if (!EnsureTextures(width, height)) return false;

        IntPtr target = _textures[_slot];
        _slot ^= 1;

        IntPtr ctx = _sharedDevice.ContextPtr;
        var ctxVtbl = *(void***)ctx;
        var updateSubresource = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void*, void*, uint, uint, void>)
            ctxVtbl[VrD3D11Device.VtblContextUpdateSubresource];
        var flush = (delegate* unmanaged[Stdcall]<IntPtr, void>)
            ctxVtbl[VrD3D11Device.VtblContextFlush];

        updateSubresource(ctx, target, 0u, null, (void*)rgbaPtr, (uint)(width * 4), 0u);
        flush(ctx);

        texture = new Texture_t
        {
            handle = target,
            eType = ETextureType.DirectX,
            eColorSpace = EColorSpace.Auto,
        };
        return true;
    }

    private bool EnsureTextures(int width, int height)
    {
        if (_width == width && _height == height && _textures[0] != IntPtr.Zero && _textures[1] != IntPtr.Zero)
            return true;

        ReleaseTextures();
        _width = width;
        _height = height;
        _slot = 0;

        var desc = new VrD3D11Device.D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = VrD3D11Device.DXGI_FORMAT_R8G8B8A8_UNORM,
            SampleCount = 1,
            SampleQuality = 0,
            Usage = VrD3D11Device.D3D11_USAGE_DEFAULT,
            BindFlags = VrD3D11Device.D3D11_BIND_SHADER_RESOURCE | VrD3D11Device.D3D11_BIND_RENDER_TARGET,
            CPUAccessFlags = 0,
            MiscFlags = 0,
        };

        IntPtr dev = _sharedDevice.DevicePtr;
        var devVtbl = *(void***)dev;
        var createTex2D = (delegate* unmanaged[Stdcall]<IntPtr, VrD3D11Device.D3D11_TEXTURE2D_DESC*, void*, IntPtr*, int>)
            devVtbl[VrD3D11Device.VtblDeviceCreateTexture2D];

        for (int i = 0; i < _textures.Length; i++)
        {
            IntPtr tex = IntPtr.Zero;
            int hr = createTex2D(dev, &desc, null, &tex);
            if (hr < 0 || tex == IntPtr.Zero)
            {
                LastError = $"CreateTexture2D({width}x{height}) failed: 0x{hr:X8}";
                ReleaseTextures();
                return false;
            }
            _textures[i] = tex;
        }
        return true;
    }

    public void ReleaseTextures()
    {
        for (int i = 0; i < _textures.Length; i++)
            VrD3D11Device.ReleaseCom(ref _textures[i]);
        _width = _height = 0;
    }

    public void Dispose()
    {
        ReleaseTextures();
        if (_ownsDevice) _sharedDevice.Dispose();
    }

    /// <summary>无头显环境自检：验证本机 D3D11 设备创建、纹理上传与释放完整通路。</summary>
    public static bool SelfTest(out string detail)
    {
        using var surf = new VrD3D11OverlaySurface();
        var buf = new byte[64 * 64 * 4];
        fixed (byte* ptr = buf)
        {
            bool ok = surf.UploadRgba((IntPtr)ptr, 64, 64, out var tex);
            detail = ok ? $"D3D11_OK tex=0x{tex.handle.ToInt64():X}" : "D3D11_FAIL " + surf.LastError;
            return ok;
        }
    }
}
