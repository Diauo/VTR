# VTR：播报延迟修复 + 测试麦克风走音效链

## 验收基线

```
dotnet build src/VTR/VTR.csproj -c Release
dotnet run --project tools/AudioWiringCheck -c Release      # 937
dotnet run --project tools/ClientStateCheck -c Release      # 50
dotnet run --project tools/UiLayoutCheck -c Release         # 245552
dotnet run --project tools/RadioEffectProbe -c Release      # 24013
```

`dotnet` 在 `/root/.dotnet/dotnet`。当前版本 1.7.0。

---

# 需求一：换台播报必须立刻响

## 现象
用户按手柄换台，界面**立刻**切换，但播报声音要等 250–500ms 才响。

## 根因（已定位，不要重新猜）

`MainForm.SelectAsync` 当前顺序：

```csharp
async Task SelectAsync(string id)
{
    borrow.Release(); borrow.Reset();
    ptt.ReleaseForRouteChange("切换频道，请释放 PTT");
    await WaitForBorrowIdleAsync();          // 等借用泵，最多 PublisherTimeoutMs+240ms
    await control.ChangeChannelAsync("select", id);   // 网络往返 + 媒体重建 + 第二次往返
    SyncState();
    AnnounceChannel(id);                     // ← 播报在最后
}
```

`SessionController.ChangeChannelAsync` 内部还有：
```
client.SelectChannelAsync()     网络往返 1
ReconcileRecipeAsync(true)      重建 LiveKit 房间连接
RefreshAsync(true)              网络往返 2
```

界面之所以"立刻"变，是因为 `ShellState.Selected` 在点击时就已经更新了
（`case "channel": Selected = value;`），而播报被压在这串 await 之后。

## 修法

**播报与切台解耦：播报在发出网络请求之前就触发。**

`AnnounceChannel` 只依赖本地数据（`state.ChannelName(id)`、`config.Feedback`、
`config.ShortNames`），不需要服务器确认。所以：

```csharp
async Task SelectAsync(string id)
{
    AnnounceChannel(id);                     // ← 提前，立刻响
    borrow.Release(); borrow.Reset();
    ptt.ReleaseForRouteChange("切换频道，请释放 PTT");
    await WaitForBorrowIdleAsync();
    await control.ChangeChannelAsync("select", id);
    SyncState();
}
```

**但要处理两个失败路径：**

1. `ChangeChannelAsync` 可能被拒绝（无权进入、无发射权限、Busy、离线）。
   此时用户听到播报但频道并没切——**这是可接受的**（用户意图明确，播报代表"我要去这个台"），
   但必须在 Toast 里说明失败，且**不要**在失败后播报回退到旧台。

   **更好：播报前先做本地预检。** `ShellState` 里已经有权限信息，
   不需要网络就能判断"这个台我进得去吗"：

   ```csharp
   var ch = state.Channels.FirstOrDefault(c => c.Id == id);
   // 与 SessionController 的守卫同源，但不发起请求。
   bool likelyOk = ch?.CanEnter == true
       && (!state.Connected || (!state.Busy
           && (ch.Kind == "broadcast" || ch.CanTransmit)));
   if (likelyOk) AnnounceChannel(id);
   ```

   这样"进不去的台"根本不会响，用户听到播报就代表"确实在切"。
   **注意**：预检只是为了避免误报，真正的守卫仍在 `SessionController` 里，
   两处必须同源逻辑，但**不要在预检里 Toast**——Toast 归 `SessionController`。
   如果预检和实际结果不一致（极小概率，如请求飞行中状态变化），
   以 `SessionController` 的结果为准，不回滚播报。

2. **同频道重复点击不应重复播报。** 点已经选中的频道，`SelectAsync` 仍会走一遍网络。
   播报提前后，连点两次会响两次。加去重：与 `ChannelSounds` 的同款 300ms 去重，
   或直接判断 `id == 当前已选中的频道 && 已经在收听` 时跳过播报。
   **推荐后者**（语义更准）：播报只在"用户明确换了目标"时响。

3. **`WaitForBorrowIdleAsync` 没有意义地拖慢播报**——这是被一起修掉的。既然播报提前了，
   它不再影响播报，保持原样。

## 验收

在 `tools/AudioWiringCheck` 里加（用现有 fake 机制，不碰声卡）：

1. **播报发生在网络请求之前**：造一个会记录调用顺序的假 transport/client，
   断言 `feedback.Calls` 里出现播报的时刻，早于 `client.SelectChannelAsync` 被调用。
   （顺序断言，不是时序断言——不依赖真实时间，稳定。）
2. 切到**新**频道：播报恰好一次。
3. 切到**当前已选中且正在收听**的频道：不播报。
4. 切台被服务器拒绝（如 `CanEnter=false`）：播报仍然发生（用户意图已表达），
   且不额外播报一次。
5. 快速连切两个不同频道：两次播报，后一句顶掉前一句（沿用现有 purge 语义，不要排队）。

---

# 需求二：按住测试麦克风要听到"处理后的声音"

## 现状
`AudioService.MonitorMic` 直接把采集到的**原始 PCM** 塞进监听缓冲：

```csharp
if (MonitorMic) _monitorBuf?.AddSamples(ShortToBytes(pcm), 0, pcm.Length * 2);
```
```csharp
_mixer.AddMixerInput(new MonoToStereoSampleProvider(_monitorBuf.ToSampleProvider()));
```

完全绕过 `RadioEffectChain`，所以听到的是原声。

## 修法

把监听缓冲接到效果链上：

```
采集 → _monitorBuf (16bit 单声道)
      → ToSampleProvider()
      → MutableRadioEffect（预设用全局默认 radio_effect；off 时透传）
      → MonoToStereoSampleProvider
      → mixer
```

**关键：监听链的效果必须与"听远端"用的同一条代码路径**，
否则"用监听测试音效"这个目的就不成立。用同一个 `MutableRadioEffect` 类型。

**预设来源**：用全局默认 `_radioFallback`（用户在设置页选的"无线电音效"）。
不要用某个频道的设置——监听是测"我这台机器处理出来什么声音"，
频道级覆盖在这里没有意义。

**切换预设要立即生效**：`ApplyRadioEffects` / `SetRadioEffect` 里现有的
`UpdateRemoteEffects()` 要把监听链也一起更新。现在它只遍历 `_remote`。

**注意**：`MutableRadioEffect` 构造需要 `ISampleProvider`，而 `_monitorBuf`
在 `CreatePlaybackMixer` 里才创建。所以效果链也要在那里建，
并且**在 `MonitorMic` 打开/关闭之间复用同一条链**（不要每次按下重建，
否则会有爆音和延迟）。`_monitorBuf.ClearBuffer()` 保留——按下瞬间的清空是对的。

**Off 时必须真正透传**：`MutableRadioEffect` 的 `off` 已经返回源指针，
这条不用改，但要在测试里断言它确实没被包装。

## 验收

在 `tools/AudioWiringCheck` 里加（注入 PCM，读 mixer 输出，与现有的声像测试同一套手法）：

1. `MonitorMic=false` 时，注进 `_monitorBuf` 的 PCM **不出现**在 mixer 输出里（现在是静音）。
2. `MonitorMic=true` 且预设为 `off` 时，输出与注入的 PCM **逐样本一致**。
3. `MonitorMic=true` 且预设为 `walkie` 时，输出与输入**不同**，
   且 80Hz 内容被衰减（用正弦测，跟 `RadioEffectProbe` 同款手法）。
4. 运行中把预设从 `walkie` 改成 `off`：下个读周期输出恢复原声（证明可变包装器生效）。
5. 监听链与远端链**互不干扰**：同时有远端流和监听信号时，
   改远端某频道的音效**不影响**监听输出。

## 硬约束

- 监听音效**绝不能**进入麦克风帧（`FrameReady` 一点都不能碰）。
  监听只是把处理后的声音送到**本机扬声器**，队友听不到。
  **这是安全红线**：如果监听的处理音频进了发送路径，等于把效果音播给全队。
- 不改 `src/VTR/Resources/vr/**`、`VrActionInput.cs`、`VrSnapshot.cs`。
- 不改 `InputMapping` 的按键语义、组合键 AND 逻辑。
- 不碰协议、不新增 NuGet 依赖。
- 播报仍然只走本机扬声器，绝不进麦克风帧。

## 验收清单
- [ ] build 0 error 0 warning
- [ ] AudioWiringCheck ≥ 937 + 新增（原有断言一条不能少）
- [ ] ClientStateCheck 全绿
- [ ] UiLayoutCheck 全绿 0 失败
- [ ] RadioEffectProbe 仍 PASS
- [ ] 版本号升到 1.7.1
- [ ] 规格有矛盾或做不到的地方，停下来在报告里说明，不要猜
