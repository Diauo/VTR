using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace VTR.Services;

/// <summary>
/// 客户端实时字幕 WebSocket 通道（连接服务端 /ws/stt?sid=...）：
/// - 上行：将本机 48kHz PCM16 麦克风帧轻量降采样为 16kHz PCM16，经有界队列异步推送（不阻塞音频采集线程）
/// - 下行：接收服务端流式增量字幕 JSON 与功能开关同步，实时回调给 SubtitleManager 与 AppState
/// - 自动指数退避重连；服务端未开启或缺少模型时自动静默空转，零额外流量。
/// </summary>
public sealed class SttClient : IAsyncDisposable
{
    private readonly record struct OutboundFrame(bool IsText, byte[] Payload);

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly Channel<OutboundFrame> _outbound = Channel.CreateBounded<OutboundFrame>(
        new BoundedChannelOptions(24) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task _worker = Task.CompletedTask;
    private string _wsUrl = "";
    private volatile bool _connected;
    private volatile bool _sttActive;
    private volatile bool _inSpeech;
    private string _speechChannelId = "";
    private bool _speechOpenMic;
    private bool _disposed;

    public bool IsConnected => _connected;

    public event Action<SubtitlePacket>? SubtitleReceived;
    public event Action<ServerFeatures>? FeaturesUpdated;

    /// <summary>将 48 kHz mono PCM16 降采样为 16 kHz mono PCM16（3:1 抗混叠均值抽取）。</summary>
    public static byte[] Downsample48kTo16kPcm16(ReadOnlySpan<short> pcm48k)
    {
        int outSamples = pcm48k.Length / 3;
        if (outSamples <= 0) return [];
        var bytes = new byte[outSamples * 2];
        for (int i = 0; i < outSamples; i++)
        {
            int idx = i * 3;
            int avg = (pcm48k[idx] + pcm48k[idx + 1] + pcm48k[idx + 2]) / 3;
            short sample = (short)Math.Clamp(avg, short.MinValue, short.MaxValue);
            bytes[i * 2] = (byte)(sample & 0xFF);
            bytes[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return bytes;
    }

    public static string BuildWsUrl(string httpBaseUrl, string sid)
    {
        string trimmed = httpBaseUrl.Trim().TrimEnd('/');
        string wsBase = trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? "wss://" + trimmed["https://".Length..]
            : trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                ? "ws://" + trimmed["http://".Length..]
                : trimmed;
        return $"{wsBase}/ws/stt?sid={Uri.EscapeDataString(sid)}";
    }

    public void SetServerSttActive(bool active)
    {
        _sttActive = active;
        if (!active && _inSpeech)
            NotifySpeechEnd();
    }

    public void Start(string httpBaseUrl, string sid)
    {
        if (_disposed || string.IsNullOrWhiteSpace(httpBaseUrl) || string.IsNullOrWhiteSpace(sid)) return;
        string url = BuildWsUrl(httpBaseUrl, sid);
        lock (_gate)
        {
            if (_wsUrl == url && _cts != null && !_cts.IsCancellationRequested) return;
            StopInternalLocked();
            _wsUrl = url;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _worker = Task.Run(() => RunLoopAsync(url, token), token);
        }
    }

    public void Stop()
    {
        lock (_gate) StopInternalLocked();
    }

    private void StopInternalLocked()
    {
        _connected = false;
        _inSpeech = false;
        _speechChannelId = "";
        _wsUrl = "";
        if (_cts != null)
        {
            try { _cts.Cancel(); } catch { }
            try { _cts.Dispose(); } catch { }
            _cts = null;
        }
    }

    public void NotifySpeechStart(string channelId, bool openMic)
    {
        if (!_sttActive || string.IsNullOrEmpty(channelId)) return;
        lock (_gate)
        {
            if (_inSpeech && _speechChannelId == channelId && _speechOpenMic == openMic) return;
            _inSpeech = true;
            _speechChannelId = channelId;
            _speechOpenMic = openMic;
        }
        EnqueueControl(new { type = "speech_start", channel_id = channelId, open_mic = openMic });
    }

    public void NotifySpeechEnd(string? channelId = null)
    {
        string cid;
        lock (_gate)
        {
            if (!_inSpeech) return;
            cid = channelId ?? _speechChannelId;
            _inSpeech = false;
            _speechChannelId = "";
            _speechOpenMic = false;
        }
        EnqueueControl(new { type = "speech_end", channel_id = cid });
    }

    /// <summary>音频采集线程热路径调用：非阻塞降采样并入队。</summary>
    public void PushMicPcm48k(short[] pcm48k)
    {
        if (!_sttActive || !_connected || !_inSpeech || pcm48k.Length < 3) return;
        byte[] pcm16k = Downsample48kTo16kPcm16(pcm48k);
        if (pcm16k.Length > 0)
            _outbound.Writer.TryWrite(new OutboundFrame(false, pcm16k));
    }

    private void EnqueueControl(object payload)
    {
        if (!_connected) return;
        byte[] utf8 = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOpts);
        _outbound.Writer.TryWrite(new OutboundFrame(true, utf8));
    }

    private async Task RunLoopAsync(string url, CancellationToken ct)
    {
        int[] backoffSec = [1, 2, 4, 8];
        int attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            using var ws = new ClientWebSocket();
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            try
            {
                using var connTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connTimeout.CancelAfter(TimeSpan.FromSeconds(8));
                await ws.ConnectAsync(new Uri(url), connTimeout.Token);
                _connected = true;
                attempt = 0;

                // 重连恢复若正在自由麦/发言，补发一次 speech_start
                string resumeCh;
                bool resumeOpenMic;
                lock (_gate)
                {
                    resumeCh = _inSpeech ? _speechChannelId : "";
                    resumeOpenMic = _speechOpenMic;
                }
                if (_sttActive && resumeCh.Length > 0)
                    EnqueueControl(new { type = "speech_start", channel_id = resumeCh, open_mic = resumeOpenMic });

                using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var recvTask = ReceiveLoopAsync(ws, sessionCts.Token);
                var sendTask = SendLoopAsync(ws, sessionCts.Token);
                await Task.WhenAny(recvTask, sendTask);
                sessionCts.Cancel();
                try { await Task.WhenAll(recvTask, sendTask); } catch { }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // 网络波动时静默退避重连，绝不干扰主语音链路
            }
            finally
            {
                _connected = false;
                if (ws.State == WebSocketState.Open)
                {
                    try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); }
                    catch { }
                }
            }

            if (ct.IsCancellationRequested) break;
            int wait = backoffSec[Math.Min(attempt++, backoffSec.Length - 1)];
            try { await Task.Delay(TimeSpan.FromSeconds(wait), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task SendLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            OutboundFrame frame = await _outbound.Reader.ReadAsync(ct);
            await ws.SendAsync(
                frame.Payload,
                frame.IsText ? WebSocketMessageType.Text : WebSocketMessageType.Binary,
                endOfMessage: true,
                ct);
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close) return;
                ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text || ms.Length == 0) continue;
            HandleIncomingJson(ms.GetBuffer(), (int)ms.Length);
        }
    }

    internal void HandleIncomingJson(byte[] utf8, int length)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8.AsMemory(0, length));
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeEl)) return;
            string? mtype = typeEl.GetString();
            if (mtype == "subtitle")
            {
                var pkt = new SubtitlePacket(
                    UtteranceId: root.TryGetProperty("utterance_id", out var u) ? u.GetString() ?? "" : "",
                    ChannelId: root.TryGetProperty("channel_id", out var c) ? c.GetString() ?? "" : "",
                    ChannelName: root.TryGetProperty("channel_name", out var cn) ? cn.GetString() ?? "" : "",
                    ChannelColor: root.TryGetProperty("channel_color", out var cc) ? cc.GetString() ?? "#68E09E" : "#68E09E",
                    SenderId: root.TryGetProperty("sender_id", out var si) ? si.GetString() ?? "" : "",
                    SenderName: root.TryGetProperty("sender_name", out var sn) ? sn.GetString() ?? "" : "",
                    Text: root.TryGetProperty("text", out var tx) ? tx.GetString() ?? "" : "",
                    IsFinal: root.TryGetProperty("is_final", out var fn) && fn.GetBoolean());
                if (!string.IsNullOrEmpty(pkt.UtteranceId))
                    SubtitleReceived?.Invoke(pkt);
            }
            else if (mtype == "features" && root.TryGetProperty("features", out var featEl))
            {
                var features = JsonSerializer.Deserialize<ServerFeatures>(featEl.GetRawText(), JsonOpts);
                if (features != null)
                {
                    _sttActive = features.SttActive;
                    FeaturesUpdated?.Invoke(features);
                }
            }
        }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Task worker;
        lock (_gate)
        {
            worker = _worker;
            StopInternalLocked();
        }
        try { await worker; } catch { }
    }
}
