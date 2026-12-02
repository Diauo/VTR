// NAudio 的 WinForms 枚举器不在跨平台目标中；任何意外设备访问都应失败。
// 采样转换、声像和混音仍使用真实 NAudio 实现。
namespace NAudio.Wave
{
    public static class WaveIn
    {
        public static int DeviceCount => throw new InvalidOperationException("Device access in audio check");
        public static WaveInCapabilities GetCapabilities(int device) => throw new InvalidOperationException("Device access in audio check");
    }
    public static class WaveOut
    {
        public static int DeviceCount => throw new InvalidOperationException("Device access in audio check");
        public static WaveOutCapabilities GetCapabilities(int device) => throw new InvalidOperationException("Device access in audio check");
    }
}
