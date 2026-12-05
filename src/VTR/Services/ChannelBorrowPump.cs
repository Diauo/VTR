namespace VTR.Services;

/// <summary>
/// 临时频道借用的收敛状态机：
/// 1. 支持「未加入的频道」：按下时临时加入并切为发射，松开后先切回原发射频道再退出临时频道；
///    若按下前已在该频道内，则松开只切回原发射频道而不退出。
/// 2. Home 粘性直到完全归位（回家且所有临时加入的频道均已退出），快速双击或切换临时频道不污染 Home。
/// 3. 松手防抖窗口（可选 releaseDebounceMs）：松开瞬间立即停 PTT，但延迟极短时间再发退房/归还，
///    手柄误操作短时间双击时可直接复用当前连接、零重连抖动。
/// 4. 与自动 PTT 配合：仅当目标临时频道媒体发布轨道真正就绪（IsTempReady）时才允许发射。
/// </summary>
public sealed class ChannelBorrowPump
{
    public const int MaxAttempts = 20;
    public const int RetryDelayMs = 100;
    public const int PublisherPollMs = 20, PublisherTimeoutMs = 10_000;

    readonly Func<string, Task> _select;
    readonly Func<string, Task>? _leave;
    readonly Func<string?> _actual;
    readonly Func<string, bool>? _isJoined;
    readonly Func<bool> _connected;
    readonly Func<string, bool> _channelPublisherReady;
    readonly Action<bool> _transferring;
    readonly Func<int, Task> _delay;
    readonly Action _settled;
    readonly int _releaseDebounceMs;

    readonly HashSet<string> _temporarilyJoined = new();
    bool pumping, rerun, hasHome;
    CancellationTokenSource? _graceCts;

    public ChannelBorrowPump(
        Func<string, Task> select,
        Func<string?> actual,
        Func<bool> connected,
        Func<bool> publisherReady,
        Action<bool> transferring,
        Func<int, Task> delay,
        Action settled,
        Func<string, Task>? leave = null,
        Func<string, bool>? isJoined = null,
        Func<string, bool>? channelPublisherReady = null,
        int releaseDebounceMs = 0)
    {
        _select = select;
        _leave = leave;
        _actual = actual;
        _isJoined = isJoined;
        _connected = connected;
        _channelPublisherReady = channelPublisherReady ?? (_ => publisherReady());
        _transferring = transferring;
        _delay = delay;
        _settled = settled;
        _releaseDebounceMs = Math.Max(0, releaseDebounceMs);
    }

    /// <summary>期望的发射频道。null 表示归还到「无发射目标」。</summary>
    public string? Desired { get; private set; }

    /// <summary>借用前的发射频道（可为 null），直到归还与退房完全落地才清除。</summary>
    public string? Home { get; private set; }
    public string? RevertTarget => Home;

    /// <summary>当前按住中的临时频道 ID（松开瞬间立即清空，用于立刻关闭自动 PTT）。</summary>
    public string? ActiveTempChannel => Borrowed ? Desired : null;

    /// <summary>临时频道已连接且媒体发布轨道已就绪，允许自动 PTT 推流。</summary>
    public bool IsTempReady => Borrowed && Desired is string ch && _actual() == ch && _channelPublisherReady(ch);

    /// <summary>是否处于正在连接/等待目标临时频道就绪的阶段。</summary>
    public bool IsTempConnecting => Borrowed && Desired is string && !IsTempReady;

    /// <summary>是否已完全归位（不在借用中、已归还 Home、且无残留临时加入频道）。</summary>
    public bool IsSettled => !hasHome && !Borrowed && _temporarilyJoined.Count == 0;

    /// <summary>当前记录为「按住时临时加入」的频道集合（供测试与调试观测）。</summary>
    public IReadOnlyCollection<string> TemporarilyJoined => _temporarilyJoined;

    public event Action<string>? Arrived;
    public event Action? StateChanged;

    /// <summary>当前是否按住临时频道。</summary>
    public bool Borrowed { get; private set; }

    /// <summary>泵是否在跑。重复请求会合并成一次重跑，不会并发发送。</summary>
    public bool Pumping => pumping;

    /// <summary>
    /// 开始借用。<paramref name="actualTx"/> 是借用前的实际发射频道；
    /// <paramref name="alreadyJoined"/> 为 false 时标记该频道为临时加入，松开后自动退出。
    /// </summary>
    public void Borrow(string channel, string? actualTx, bool alreadyJoined = true)
    {
        CancelGrace();
        // 实际频道滞后于期望值，归还在途时再次按下必须沿用最初的 Home（即使最初 Home 为 null）。
        if (!hasHome)
        {
            Home = actualTx;
            hasHome = true;
        }
        bool joinedBefore = alreadyJoined || (_isJoined != null && _isJoined(channel) && !_temporarilyJoined.Contains(channel));
        if (!joinedBefore && channel != Home)
            _temporarilyJoined.Add(channel);
        Borrowed = true;
        Desired = channel;
        StateChanged?.Invoke();
    }

    /// <summary>松开临时频道键：立即结束借用态（立刻停自动 PTT），将期望切回 Home 并退出临时加入的频道。</summary>
    public void Release()
    {
        if (!Borrowed) return;
        Borrowed = false;
        Desired = Home;
        StateChanged?.Invoke();
    }

    /// <summary>丢弃借用状态（手动切台、退出登录等，由用户新意图接管）。</summary>
    public void Reset()
    {
        CancelGrace();
        Borrowed = false;
        hasHome = false;
        Desired = Home = null;
        _temporarilyJoined.Clear();
        rerun = false;
        StateChanged?.Invoke();
    }

    void CancelGrace()
    {
        var cts = Interlocked.Exchange(ref _graceCts, null);
        if (cts == null) return;
        try { cts.Cancel(); } catch { }
        cts.Dispose();
    }

    /// <summary>把实际频道推向期望目标。泵在跑时只登记一次重跑。</summary>
    public async Task PumpAsync()
    {
        if (pumping) { rerun = true; return; }
        pumping = true;
        try
        {
            do
            {
                rerun = false;
                await ConvergeAsync();
            }
            while (rerun && _connected());
            _settled();
            StateChanged?.Invoke();
        }
        finally { pumping = false; }
    }

    async Task ConvergeAsync()
    {
        // 松手防抖：防止 VR 手柄误触快速双击触发无意义的退房+重进；
        // 松手瞬间 Borrowed 已为 false（自动 PTT 已立即断开），防抖只延迟网络归还/退房。
        if (!Borrowed && hasHome && _releaseDebounceMs > 0)
        {
            var cts = new CancellationTokenSource();
            var prev = Interlocked.Exchange(ref _graceCts, cts);
            prev?.Dispose();
            try { await Task.Delay(_releaseDebounceMs, cts.Token); }
            catch (OperationCanceledException) { }
            finally
            {
                if (Interlocked.CompareExchange(ref _graceCts, null, cts) == cts) cts.Dispose();
            }
            if (Borrowed || !hasHome) return;
        }

        // 第 1 阶段：若需要切换发射目标（借用到临时频道，或归还到非空 Home），先执行 select。
        // 归还时先 select(Home) 再 leave(temp)，避免发射频道瞬间跌空导致 UI 闪烁。
        string? last = null;
        int attempt = 0;
        while (_connected() && Desired is string target && target != _actual() && attempt < MaxAttempts)
        {
            if (last != target) { last = target; attempt = 0; }
            attempt++;
            _transferring(true);
            try
            {
                await _select(target);
                if (Desired == target && _actual() == target && _connected())
                    await AwaitPublisherAsync(target);
            }
            finally { _transferring(false); }

            // 若在借用请求在途期间松手且启用了松手防抖，交给下一轮进入松手防抖窗口再归还。
            if (!Borrowed && hasHome && _releaseDebounceMs > 0 && target != Home) { rerun = true; return; }

            if (Desired is string now && now != _actual() && _connected())
                await _delay(RetryDelayMs);
        }

        // 若目标已在当前频道（例如双击复用了同一临时频道，或之前已预热），仍确认媒体发布轨道就绪。
        if (_connected() && Borrowed && Desired is string held && held == _actual() && !_channelPublisherReady(held))
        {
            _transferring(true);
            try { await AwaitPublisherAsync(held); }
            finally { _transferring(false); }
        }

        // 第 2 阶段：退出不再需要的临时加入频道（松开后的临时频道，或切换临时 A→B 后不再按住的 A）。
        if (_connected() && _leave != null && _temporarilyJoined.Count > 0)
        {
            foreach (var tempId in _temporarilyJoined.ToArray())
            {
                // 当前正按住该临时频道或它是 Home，不得退出。
                if (Borrowed && Desired == tempId) continue;
                if (hasHome && Home == tempId) { _temporarilyJoined.Remove(tempId); continue; }
                // 若在归还 Home 途中用户又重新按住了该临时频道，立即中止退出。
                if (!_connected()) break;
                try
                {
                    await _leave(tempId);
                    if (!(Borrowed && Desired == tempId))
                        _temporarilyJoined.Remove(tempId);
                }
                catch { /* 网络异常由上层重连逻辑处理 */ }
            }
        }

        // 第 3 阶段：结算归位或到达事件。
        if (!_connected()) return;
        if (Borrowed && Desired is string arrived && arrived == _actual())
        {
            Arrived?.Invoke(arrived);
            StateChanged?.Invoke();
            return;
        }
        if (!Borrowed && hasHome && _temporarilyJoined.Count == 0 && (Home == null || _actual() == Home))
        {
            string? returned = Home;
            Home = null;
            hasHome = false;
            if (returned != null) Arrived?.Invoke(returned);
            StateChanged?.Invoke();
        }
    }

    async Task AwaitPublisherAsync(string target)
    {
        long deadline = Environment.TickCount64 + PublisherTimeoutMs;
        while (!_channelPublisherReady(target) && Environment.TickCount64 < deadline
               && Desired == target && _connected())
            await _delay(PublisherPollMs);
    }
}
