namespace VTR.Services;
public sealed class RoomVoice
{
    public event Action<string, string, byte[]>? DataReceived;
    public void Emit(string channel, byte[] data) => DataReceived?.Invoke(channel, "vtr.bgm.state", data);
}
