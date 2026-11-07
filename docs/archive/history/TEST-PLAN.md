> 历史资料，已失效，仅用于回溯；实施遵循 [v1.3.1](../../design/VTR-Design-v1.3.1.md)。

# VTR PoC 0.1 · 测试计划与已完成的预检

## 0. 已完成的网络预检（A0，2026-10-31，在 ALPHA 上执行）

目的：先确认「服务器这条路」通不通，避免把网络问题误判成 SDK 问题。

方法：用 livekit-client 2.17.1 起两个客户端，信令走本机 nginx 的 49031 纯 HTTP，
媒体走 LiveKit 公告的公网地址（`node_ip = 211.136.195.100`）。

结果：**通过**。

- 两个参与者都进入房间 `vtr-a0`，各自发布一条 `audio/red` 轨；
- 服务端日志确认选中候选：
  - `[local][selected:1] udp4 host 211.136.195.100:49035`
  - `[local][selected:1] udp4 host 211.136.195.100:49036`
  - `connectionType: udp`
- 订阅侧 `sub_tracks = 1`，说明媒体真的流过去了。

限制：这是从服务器自身发起的 hairpin 测试，证明「公网 IP + UDP 49032-49039 映射可用」，
但**不能替代**两台不同 NAT 后的真实客户端测试。

## 0.1 已完成：LiveKit .NET SDK 运行时探针（2026-10-31）

目的：Windows 版还没法跑，先用同一套 SDK + 同样的调用方式在 Linux 上验证「代码逻辑能不能真的出声」。

工具：`tools/LkProbe`（net10.0 控制台，引用 Livekit.Rtc.Dotnet 0.1.4，linux-x64 原生库）。

结果：**PASS**

```
[sub] connected, remotes=0
[pub] published track sid=TR_AVwMAnSK7pRty
[sub] participant connected: probe-pub
[sub] TrackSubscribed probe-pub kind=KindAudio
[pub] pushed 200 frames in 2045 ms
[sub] remotes=1 frames=346 samples=166080
RESULT=PASS
```

这验证了 VTR 用到的全部关键 API：`AudioSource(48000,1)`、`AudioFrame(buf,48000,1,480)`、
`CaptureFrameAsync`、`AudioStream(track,48000,1)` + `WithCancellation`、`DataArray`、
`TrackSubscribed` 事件与 `PublishTrackAsync`。

附带观察：Rust SDK 会打一条 `publisher data channel '_data_track' closed unexpectedly`
的 ERROR，属无害噪音（数据通道未使用），不影响音频。

## 1. 阶段 A：SDK 兼容性（待实机）

| 步骤 | 期望 |
|---|---|
| 启动 VTR，填 Token，连接 | 状态变「已连接」，日志出现「麦克风轨道已发布」 |
| 第二个客户端（另一台机器/另一身份）连接 | 双方「房间人数」= 2 |
| 一方说话 | 另一方听到，无致命异常 |

失败时按顺序排查：Token 权限 → 服务器地址（ws 而非 wss）→ 原生 DLL 是否在 exe 旁 → 服务端版本。

## 2. 阶段 B：真实麦克风双向通话

- 选择麦克风/扬声器 → 重启采集与播放；
- 持续对话 3 分钟：无持续积压、无明显断续；
- 切换设备（USB 耳机插拔）后能恢复。

## 3. 阶段 C：SteamVR 后台追踪

- 先启动 SteamVR，再启动 VTR：界面显示「追踪正常」；
- 抬起手柄：左右手距离实时变化（cm）；
- VRChat 前台运行时，距离仍在刷新（这是关键验收点）；
- 关闭 SteamVR：界面显示「未检测到头显」，不崩溃。

附加实验：记录扳机/握持键在 VRChat 前台时是否变化（`L:T-/G-` 显示位）。

## 4. 阶段 D：空间手势 PTT

| 条件 | 期望 |
|---|---|
| 手柄靠近头显 < 20cm 持续 80ms | PTT ON，指示灯变绿，日志「PTT ON → 开始发射」 |
| 离开 > 28cm | PTT OFF，日志「PTT OFF → 静音门控」 |
| PTT OFF 时说话 | 对端完全听不到（关键） |
| 追踪丢失 | 立刻 OFF |
| 断开连接 | 立刻 OFF |

阈值在界面上可调（进入/退出/去抖），改动即时生效。

## 5. 阶段 E：界面

- 不阻塞：连接、音频、追踪同时运行时 UI 仍可拖动、按钮可点。

## 6. 阶段 F：打包与性能

- 用 `dist/folder` 与 `dist/single` 两套产物分别在**未装 .NET 10** 的机器上启动；
- 记录首次/二次启动耗时；
- 记录 S1–S6 六种场景的工作集/私有字节/CPU（每场景 ≥10 分钟，最后一轮 ≥30 分钟）。

### 首字延迟测量建议（本阶段只收集，不优化）

在 `PttController` 触发 ON 的时刻打时间戳，在对端 `PushRemote` 收到第一个非静音帧时打时间戳，
两者之差即端到端首字延迟。PoC 阶段先记录，不做门控提前量。

## 7. 交付记录模板

| 项目 | 设备/环境 | 结果 | 备注 |
|---|---|---|---|
| 双人通话 | | | |
| 手柄距离 | | | |
| PTT 触发 | | | |
| 断连恢复 | | | |
| 内存/CPU | | | |
