# VTR 两个需求：临时频道提示音 UI + 按频道左右声道

## 仓库与验证命令

工作在 `/root/workspace/vtr`（已 git 仓库）。验收命令：

```
dotnet build src/VTR/VTR.csproj -c Release
dotnet run --project tools/AudioWiringCheck -c Release
dotnet run --project tools/ClientStateCheck -c Release
dotnet run --project tools/UiLayoutCheck -c Release
```

`dotnet` 在 `/root/.dotnet/dotnet`，必要时 `export PATH=/root/.dotnet:$PATH`。

---

# 需求一：临时频道提示音的选择入口

## 现状
配置项已存在且被 `ChannelSounds` 使用，但**界面上没有任何入口**：
- `AppConfig.TempFeedback`（int，0=关 / 1=开，默认 1）
- `AppConfig.TempSounds`（`Dictionary<string,string>`，频道 ID → 音名）

## 要做的界面
在 VR 页「临时频道」那两行上，每行加一个提示音选择控件。

- 位置：每行右端，**在现有「删除」按钮左边**。当前「删除」占 `x + w - 60` 宽 60，
  所以新按钮放 `x + w - 60 - 74` 宽 74（两者之间留 2px 缝，不要相切——`RectangleF.IntersectsWith`
  把相切判为相交，`UiLayoutCheck` 会报重叠）。
- 形态：**循环切换按钮**，文字显示当前值，点击轮换。
  取值顺序：`无 → ding → pop → buzz → click → radio`，循环。
  显示文字用 `提示音:无` / `提示音:ding` 这样，宽 74 放得下（字号 12）。
- 写入：`TempSounds[channelId] = 音名`；选「无」时从字典里**删除该键**（不要存空字符串）。
- 落盘：调用现有的保存路径（`LocalPreferences.Save()` 之类），与其它设置一致。

## temp_feedback 总开关
在「切台播报」那一行**下方**加一行开关：`临时频道提示音`，两态（开/关），
绑定 `AppConfig.TempFeedback`（0/1）。

- 关掉时：临时频道不再有任何提示音或播报（`ChannelSounds.Enabled=false` 已实现）。
- 加上这一行后，下方「当前识别」那两行需要**整体下移 30px**，并确认不会和
  「SteamVR 未运行」的灰罩或底部边界重叠。必须自己核对 VR 页在 960 宽和 1680 宽下都不越界。

## 必须补的测试（`tools/UiLayoutCheck`）
- 新控件存在且可点击（命中区非空、无重叠）
- 循环切换的取值顺序正确（无→ding→pop→buzz→click→radio→无）
- 「无」写回后 `TempSounds` 里没有该键
- 布局在 960 / 1120 / 1680 三个宽度下都不与其他元素重叠

---

# 需求二：按频道设置左右声道（声像）

## 用户需求原文
「有人玩家提到应该让频道的声音可以被设置为左右声道，比如红队左声道，指挥右声道，
这样能很好地分辨信息来源。我的想法是，如果频道属于收/听中的状态，就可以右键设置声道。
声道不唯一，一个声道可以有多个频道。」

## 语义（按此实现，不要自行发挥）
- 每个**语音频道**有一个**声像（pan）**设置：**左 / 中 / 右**三档（不是连续值）。
- **广播频道（`Kind == "broadcast"`）不参与声像**：右键菜单不出现声道项，
  即使它在收听集合里也不显示。广播是独占的全频道播报，没有分声道的信息来源意义。
- 只有**正在收听**的语音频道（`state.Listening` 包含它，且 `Kind != "broadcast"`）能设置。
- 多个频道可以设为同一个声道（例如红队和蓝队都在左）。
- 设置是**本机偏好**，不上服务器（其他人听不到你的声像设置）。存本地配置。
- 默认 = 中（原样播放）。

## 数据与配置
`AppConfig` 增加：
```
channel_pans={"<channelId>":"left"|"center"|"right"}
```
读取/写回照 `short_names` 的现有写法。坏 JSON 回退空字典，不崩溃。

## 音频实现（关键，容易做错）

**当前 mixer 是单声道**：`AudioService.StartPlaybackCore` 里
`new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 1))`。
单声道没法区分左右，必须改成**双声道输出**。

改造要点：
1. `MixingSampleProvider` 改成 `WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2)`（立体声）。
2. 每一路远端输入（`RemoteChannel.Provider`）从单声道转成立体声并施加声像：
   - 链路：`BufferedWaveProvider(16bit 单声道) → ToSampleProvider() → PanningSampleProvider`
   - `PanningSampleProvider.Pan`：-1 = 全左，0 = 中，1 = 全右。**注意它的输出是立体声**。
   - 用 `PanningSampleProvider` 的 `PanStrategy` 默认值即可，**不要**自己做左右增益矩阵，
     除非默认策略的等功率曲线在此场景明显不对——若是如此请在报告里说明理由。
3. **监听麦克风**（`_monitorBuf`）也是单声道，接进 mixer 前必须转立体声
   （`MonoToStereoSampleProvider`，居中）。
4. **BGM 不走这个 mixer**（`BgmPlayer` 有自己的 `WaveOutEvent`），不要动它。
5. `PlayTestTone` 造的测试音也要转立体声再进 mixer，否则格式不匹配会抛异常或静音。

参考：`NAudio.Wave.SampleProviders` 里有 `MonoToStereoSampleProvider` 和 `PanningSampleProvider`，
都在 `NAudio.Core` 2.2.1 里，无需新增 NuGet 依赖。

## 接口
`AudioService` 增加：
```csharp
/// <summary>设置某频道的声像。channelId 为空或未知 → 居中。</summary>
public void SetChannelPan(string channelId, string pan);   // "left" | "center" | "right"
public void ApplyChannelPans(IReadOnlyDictionary<string, string> pans);
```
远端流的 key 形如 `<channelId>|<personName>`（见 `RoomVoice`），
所以按 key 的前缀 `channelId` 找到对应频道，取该频道的 pan 应用到这一路的 provider。
`ApplyChannelPans` 要对**已存在**的远端流立即生效（用户改设置当下就要听到变化），
并且**新建**的远端流也要用当前 pan（`EnsureRemote` 里取一次当前值）。

## 界面：右键菜单
频道行的命中区 `Action == "channel"`，`ShellState.ContextMenu` 已有分支，
在现有的频道菜单项里增加三项（分隔感靠文字即可，现有菜单无分隔线）：

```
声道：左    → action "channel-pan", value "<channelId>|left"
声道：中    → action "channel-pan", value "<channelId>|center"
声道：右    → action "channel-pan", value "<channelId>|right"
```

- 当前生效的那一项前面加 `✓ `（照现有 `grant` 菜单的写法）。
- **只有 `Listening` 包含该频道、且该频道 `Kind != "broadcast"` 时**才显示这三项；
  否则不显示（菜单里只有其它项或为空）。
- 选中后写 `AppConfig.ChannelPans`、调用 `audio.ApplyChannelPans(...)`、保存配置。

## 必须补的测试（`tools/AudioWiringCheck`）
用一个可注入的假采样链验证（不要真的开声卡）：
1. `left` → 左声道有信号、右声道接近静音
2. `right` → 右声道有信号、左声道接近静音
3. `center` → 两声道都有信号且基本相等
4. 同一声道可以有多个频道（两个频道都设 left，互不影响、都只出左）
5. 未知频道 ID → 居中，不抛异常
6. `ApplyChannelPans` 对已存在的流立即生效
7. 混音器是立体声（输出格式 Channels == 2）
8. 单声道输入接立体声 mixer 不会静音或出错（这是最容易翻车的地方）
9. **广播频道不参与声像**：给它设 pan 不产生任何效果（仍居中），
   且右键菜单对广播频道不出现声道项

## 验收清单（做完逐条自查并报告）
- [ ] build 0 error 0 warning
- [ ] AudioWiringCheck 全绿（原有 114 条一条都不能少 + 新增至少 8 条）
- [ ] ClientStateCheck 全绿
- [ ] UiLayoutCheck 全绿（166445 条，0 失败；新增控件后断言数会增加，这正常）
- [ ] 无新增 NuGet 依赖
- [ ] 不改 `src/VTR/Resources/vr/**`、`VrActionInput.cs`、`VrSnapshot.cs` 的既有字段形状
- [ ] 不改 `InputMapping` 的按键判定语义（摇杆/扳机/握持可组合是刻意设计）

## 硬约束
- **声像是本机偏好，绝不上报服务器**，不要改协议、不要加 API 字段。
- **绝不把提示音或 BGM 混进麦克风帧**（`FrameReady` 链路一点都不能碰）。
- 音频线程安全：`_mixGate` 已有的锁语义不要破坏；`PanningSampleProvider.Pan` 是简单字段，
  在 UI 线程改、音频线程读，可以接受（float 读写是原子的）。
- 代码风格跟随现有文件：中文注释写「为什么」，不写流水账。不要用 `var` 以外的花哨语法。
- 如果发现规格里某处自相矛盾或做不到，**停下来在报告里说明**，不要擅自猜一个实现。
