namespace VTR.Services;

/// <summary>
/// 临时频道借用的收敛泵。
///
/// 借用（按住）和归还（松开）都只是「期望发射频道」的变化，真正的切换由单个泵
/// 串行执行——服务器不接受并发 select，而且配方切换本身会静音房间。
///
/// 关键：泵在一次请求之后必须重新读期望目标，不能直接退出。
/// 泵在 await 网络请求期间用户完全可能已经松开按键；那次归还调用会因为
/// 「泵已经在跑」被挡掉，如果泵随后就 break 走人，实际频道会永远停在临时频道上，
/// 再也回不到原频道——现象就是「松开按键后偶尔切不回去」。
/// </summary>
public sealed class ChannelBorrowPump
{
    /// <summary>同一个目标的连续重试上限（频道被拒、版本竞争等）。</summary>
    public const int MaxAttempts = 20;
    /// <summary>两次切换之间的喘息，避免和配方推送撞车。</summary>
    public const int RetryDelayMs = 120;
    /// <summary>等新发射房间就绪的轮询间隔与总超时。</summary>
    public const int PublisherPollMs = 50, PublisherTimeoutMs = 10_000;

    readonly Func<string, Task> _select;
    readonly Func<string?> _actual;
    readonly Func<bool> _connected;
    readonly Func<bool> _publisherReady;
    readonly Action<bool> _transferring;
    readonly Func<int, Task> _delay;
    readonly Action _settled;

    bool pumping, rerun;

    public ChannelBorrowPump(
        Func<string, Task> select,
        Func<string?> actual,
        Func<bool> connected,
        Func<bool> publisherReady,
        Action<bool> transferring,
        Func<int, Task> delay,
        Action settled)
    {
        _select = select;
        _actual = actual;
        _connected = connected;
        _publisherReady = publisherReady;
        _transferring = transferring;
        _delay = delay;
        _settled = settled;
    }

    /// <summary>期望的发射频道。null 表示没有可归还的目标。</summary>
    public string? Desired { get; private set; }

    /// <summary>借用前的发射频道，归还时回到这里。</summary>
    public string? RevertTarget { get; private set; }

    /// <summary>当前是否按住临时频道。</summary>
    public bool Borrowed { get; private set; }

    /// <summary>泵是否在跑。重复请求会合并成一次重跑，不会并发发送。</summary>
    public bool Pumping => pumping;

    /// <summary>
    /// 开始借用。<paramref name="actualTx"/> 是借用前的实际发射频道；
    /// 只有第一次借用会记录归还目标，连续借用不会把临时频道记成「原频道」。
    /// </summary>
    public void Borrow(string channel, string? actualTx)
    {
        if (!Borrowed) RevertTarget = actualTx;
        Borrowed = true;
        Desired = channel;
    }

    /// <summary>归还到借用前的频道。重复调用无副作用。</summary>
    public void Release()
    {
        if (!Borrowed) return;
        Borrowed = false;
        Desired = RevertTarget;
        RevertTarget = null;
    }

    /// <summary>丢弃借用状态（退出登录等）。</summary>
    public void Reset()
    {
        Borrowed = false;
        Desired = RevertTarget = null;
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
            // 配方切换会静音房间，借用完成后按当前 PTT 状态恢复。
            _settled();
        }
        finally { pumping = false; }
    }

    async Task ConvergeAsync()
    {
        // 目标变化时重置预算：借用→归还 是一次新的工作，
        // 不该和上一次借用共享同一份重试额度，否则松手后可能已无额度可用。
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
            // 只有还没到位才喘息：这句 delay 是给重试留的，成功切换后不该拖慢收敛。
            if (Desired is string now && now != _actual() && _connected())
                await _delay(RetryDelayMs);
        }
    }

    async Task AwaitPublisherAsync(string target)
    {
        // 等新发射房间就绪再解除屏蔽，避免把预期内的交接当成安全事件。
        long deadline = Environment.TickCount64 + PublisherTimeoutMs;
        while (!_publisherReady() && Environment.TickCount64 < deadline
               && Desired == target && _connected())
            await _delay(PublisherPollMs);
    }
}
