# VTR：无线电音效模拟

## 已有的验收基线

```
dotnet build src/VTR/VTR.csproj -c Release
dotnet run --project tools/AudioWiringCheck -c Release      # 152 条
dotnet run --project tools/ClientStateCheck -c Release      # 50 条
dotnet run --project tools/UiLayoutCheck -c Release         # 235731 条
```

`dotnet` 在 `/root/.dotnet/dotnet`。

## 已落地的原型（你可以直接用，不要重写）

`src/VTR/Services/RadioEffectChain.cs` 已经写好并通过离线验证：

- `RadioTone` 记录：`HighPassHz / LowPassHz / PeakDb / Drive / CrushBits / Noise`
  预设有 `Off`、`WalkieTalkie`、`Combine` 三个。
- `RadioEffectChain.Build(ISampleProvider mono, RadioTone tone)`：
  高通 → 低通 → 峰值 EQ → 饱和+位深压缩 → 底噪 → 转立体声。
- `BiQuadSampleFilter`：把 NAudio 的 `BiQuadFilter` 包成 `ISampleProvider`（NAudio 没有现成的）。
- `SaturationProvider`：`tanh` 软饱和 + 量化到位深。
- `NoiseProvider`：叠加恒定底噪。

**实测数据**（`tools/RadioEffectProbe` 已验证，你可以重跑）：
```
1200Hz 通过 0.674 / 80Hz 0.035 / 12kHz 0.029     带通有效
关闭档 0.3536 → 0.3535                            透明
过载 6.0 → 1.01                                   饱和压得住，无 NaN
底噪 联合军 0.0058 / 关闭 0.0000
输出 2 声道                                       可直接进混音器
```

---

# 要做的三件事

## 一、把效果链接进接收链路

`AudioService.EnsureRemote` 目前是：
```
BufferedWaveProvider(16bit 单声道) → ToSampleProvider() → PanningSampleProvider(...)
```

改成：
```
BufferedWaveProvider → ToSampleProvider()
  → RadioEffectChain.Build(mono, 当前预设)     ← 注意：它已经输出立体声
  → PanningSampleProvider(...)                 ← 这个要接在立体声之后
  → mixer
```

**关键顺序：效果链必须在声像之前。** 效果链内部是单声道处理（带通/饱和对单声道做才对），
出口转立体声，再由 `PanningSampleProvider` 分配左右。顺序反了会导致左右声道各被滤一遍、
且底噪被声像放大。

**但 `PanningSampleProvider` 的输入必须是单声道。** 所以正确接法是：

```
BufferedWaveProvider → ToSampleProvider()          (单声道)
  → 效果链（内部单声道，不转立体声）
  → PanningSampleProvider
  → mixer（立体声）
```

即把 `RadioEffectChain.Build` 末尾的 `MonoToStereoSampleProvider` 去掉，
改成单独提供 `BuildMono(mono, tone)` 返回单声道链，供远端流使用；
现有的 `Build` 保留给需要立体声输出的场合（如测试）。

## 二、音效预设与开关

`AppConfig` 增加：
```
radio_effect=off|walkie|combine      # 全局默认，默认 off
radio_effect_channels={"<id>":"walkie"|"combine"|"off"}   # 按频道覆盖，可空
```
读取/写回照 `channel_pans` 的写法，坏 JSON 回退。

- 传 `off` 时整条链必须**完全透传**（不能有底噪、不能有滤波）。
  原型已保证这一点（`Off` 预设的 `Drive=1`、`Noise=0`、滤波器在 20/20000Hz），
  但你要确保 `Off` 时**连 provider 都不包装**，避免白跑一次浮点运算。
- 按频道覆盖优先于全局默认。

`AudioService` 增加：
```csharp
public void SetRadioEffect(string channelId, string preset);   // "off"|"walkie"|"combine"
public void ApplyRadioEffects(IReadOnlyDictionary<string, string> perChannel, string fallback);
```
远端 key 形如 `<channelId>|<person>`，取前缀查预设。
**改预设要对已存在的流立即生效**——但效果链是重建 provider，
不能在音频线程里换链。做法：把效果链换成「可变预设的包装器」，
预设变化时只改一个字段，不重建整条链。如果你判断重建更清晰，
必须在 `_mixGate` 内、且用 `_mixer.RemoveMixerInput/AddMixerInput` 平滑替换，
并在报告里说明为什么这样不会有杂音。

## 三、界面

### 设置页
在「切台播报」那一组附近加一个下拉/循环按钮：`无线电音效: 关 / 对讲机 / 联合军`，
绑定 `AppConfig.RadioEffect`（全局默认）。

### 频道右键菜单
在已有的「声道：左/中/右」**下面**加三项（同一个 `AddPanMenu` 附近）：
```
音效：关     → action "channel-effect", value "<channelId>|off"
音效：对讲机 → action "channel-effect", value "<channelId>|walkie"
音效：联合军 → action "channel-effect", value "<channelId>|combine"
```
- 当前生效项带 `✓ `。
- **只有正在收听的语音频道才有**（与声道同样的可见性条件：
  `Live.Listening` 包含且 `Kind != "broadcast"`）。
- **广播频道不出现音效项**——与声道规则一致。

## 必须补的测试

在 `tools/AudioWiringCheck` 里加（用注入 PCM 的方式，不要开声卡）：
1. `off` 预设下输出与输入一致（无底噪、无滤波）
2. `walkie` 预设衰减 80Hz 与 12kHz，保留 1.2kHz
3. `combine` 预设与 `walkie` 输出明显不同
4. 按频道覆盖生效、未覆盖的频道用全局默认
5. 改预设对已存在的流立即生效
6. **广播频道不参与音效**（与声道一致）
7. 未知频道用全局默认，不抛异常
8. 声像与音效同时生效：设 left + walkie，输出仍只有左声道，且频响已变
   （这条最容易翻车，必须测）

## 验收清单
- [ ] build 0 error 0 warning
- [ ] AudioWiringCheck ≥ 152 + 新增（原有断言一条不能少）
- [ ] ClientStateCheck 全绿
- [ ] UiLayoutCheck 全绿，0 失败
- [ ] 无新增 NuGet 依赖（只用 NAudio.Core 2.2.1 已有的 BiQuadFilter）
- [ ] 不改 `src/VTR/Resources/vr/**`、`VrActionInput.cs`、`VrSnapshot.cs`
- [ ] 不改 `InputMapping` 按键语义
- [ ] `tools/RadioEffectProbe` 仍然 PASS（如你改了效果链的参数，同步更新它）

## 硬约束
- **音效只作用于接收端（听到的声音）**，绝不进麦克风帧（`FrameReady` 一点都不能碰）。
- **音效是本机偏好，不上报服务器**，不碰协议。
- 预设在音频线程被读取，必须是无锁读（用 `volatile` 字段或不可变对象整体替换）。
- 不许引入削波：`combine` 预设最坏情况输出峰值不得超过 1.0。
- 代码风格跟随现有文件：中文注释写「为什么」。不要写流水账。
- 规格有矛盾或做不到的地方，**停下来在报告里说明**，不要擅自猜。
