namespace VTR.Services;

/// <summary>
/// 换台播报的文案选择。
///
/// 抽出成纯函数是为了能测：ChannelFeedback 本身走 SAPI，在无音频设备的构建机上
/// 只会落进 catch，测不出「选对了哪个名字」。这里只管选名字，不管发声。
/// </summary>
public static class ChannelAnnouncement
{
    public const int Off = 0, Beep = 1, Short = 2, Full = 3, BeepThenShort = 4;

    /// <summary>
    /// 频道简称。优先用本地覆盖表；没配过就去掉「频道」「广播」这类通用后缀。
    ///
    /// 必须真的变短：否则「简称」与「全名」两档播出来是同一句话，设置形同虚设。
    /// 只剩两三个字时原样返回——再砍就听不出是哪个台了。
    /// </summary>
    public static string ShortName(string id, string full, IReadOnlyDictionary<string, string>? overrides)
    {
        if (overrides is not null && overrides.TryGetValue(id, out var custom) && !string.IsNullOrWhiteSpace(custom))
            return custom;
        foreach (string suffix in new[] { "频道", "广播", "通信" })
            if (full.Length - suffix.Length >= 2 && full.EndsWith(suffix, StringComparison.Ordinal))
                return full[..^suffix.Length];
        return full;
    }

    /// <summary>该档位是否需要朗读（0=关、1=纯提示音 都不朗读）。</summary>
    public static bool Speaks(int mode) => mode is Short or Full or BeepThenShort;

    /// <summary>该档位是否需要先响一声提示音。</summary>
    public static bool Beeps(int mode) => mode is Beep or BeepThenShort;
}
