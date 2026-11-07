> 历史资料，已失效，仅用于回溯；实施遵循 [v1.3.1](../../design/VTR-Design-v1.3.1.md)。

# 已知问题 / 风险（PoC 0.1）

按「会不会在实机上咬人」排序。

## 1. LiveKit 信令证书已过期（阻塞 wss，已用 ws 绕过）

- `liziiptv.site` 的 Let's Encrypt 证书 `notAfter = 2026-05-07`，acme.sh 是**手动 DNS-01** 模式
  （`Le_Webroot=dns`，无 DNS API 凭据），所以没有自动续期。
- 影响：任何走 `wss://liziiptv.site:49030/livekit` 的客户端都会 TLS 校验失败；
  旧网页语音这半年在浏览器里也是证书报错状态。
- 绕过：已在 voicelobby 的 nginx 增加纯 HTTP 监听 `49031 → /livekit/`（只代理信令，其余 404），
  并在 frpc 增加 TCP 代理 `vtr-ws`（49031 → 127.0.0.1:49031）对外暴露。
  PoC 默认地址：`ws://211.136.195.100:49031/livekit`（已用真实 SDK 从公网 IP 验证 PASS）。
- 正式修复：在 DNS 服务商加一条 TXT 记录完成 DNS-01 续期，然后把客户端地址换回 wss。
  **需要能改 liziiptv.site DNS 的人操作。**

## 2. LiveKit 社区 SDK 单一维护者

- `Livekit.Rtc.Dotnet` 最新版本就是 **0.1.4**（Apache-2.0，作者 pabloFuente）。
- 定位写的是「.NET server applications」，不是官方客户端 SDK；官方生态里 .NET 标注为 community。
- 版本已锁死 0.1.4。若后续停更或与 LiveKit Server 协议不兼容，退路是官方 C++ SDK 或 Rust SDK
  （Rust 有官方 `livekit/rust-sdks`，Windows 支持）。

## 3. 包体积超出 50MB 期望

- 实测：目录发布 138 MB，ZIP 58 MB；单文件 exe 137 MB，ZIP 54 MB。
- 主要占用：`livekit_ffi.dll` 24 MB、`System.Private.CoreLib` 15 MB、`System.Windows.Forms` 13 MB、
  `System.Private.Xml` 7.4 MB、`System.Windows.Forms.Design` 5.8 MB。
- 按任务书要求，未做裁剪（Trimming / Native AOT 均未启用），保留真实数据。

## 4. PTT 手势的实机不确定性

- 20cm/28cm 阈值是按「手抬到脸前」估的，未在真实头显上校准；GUI 可调。
- 若玩家手臂前伸/持枪姿势时手柄自然靠近头显，可能误触发；需要实机观察后再定迟滞参数。

## 5. OpenVR 报 121 —— 已定案（2026-11-03 实机审计）

**症状**：SteamVR 明明在运行，VTR 仍报 `Init_NoServerForBackgroundApp(121)`。

**真因（两个独立因素叠加，必须分开看）**：

1. **游戏走的不是 SteamVR 运行时（主因）**
   指挥官此前把 OpenXR 运行时切到了 **VDXR**（Virtual Desktop）。VRChat 因此完全不经 SteamVR，
   OpenVR 侧永远看不到位姿 —— 即使 vrserver.exe 因为别的原因在跑。
   把运行时切回 **SteamVR** 后，VTR 立刻正常。
   检查项：`HKLM\SOFTWARE\Khronos\OpenXR\1\ActiveRuntime` 必须是
   `...\SteamVR\steamxr_win64.json`。**"SteamVR 在运行" 不代表游戏在用 SteamVR。**

2. **SteamVR 以管理员身份运行 → 客户端也必须提权（次因）**
   审计确认 steam.exe / vrserver.exe / vrmonitor.exe 全是 elevated=1。
   中完整性客户端 `OpenProcess(vrserver)` 被拒（`拒绝访问 5`），vrclient 也报 121。
   2026-11-03 的对照：管道 `SteamVR_Namespace` 与 `VR_ServerPipe_5688` 都在，
   但非提权探针仍是 121 —— 这就是纯权限路径。

**判定方法**：看 `C:\Program Files (x86)\Steam\logs\vrclient_<App>.txt`
  · `WaitNamedPipe ... failed` → 管道不存在（SteamVR 没起 / 卡死）
  · `Unable to open process id=... 拒绝访问 (5)` → 权限不足（SteamVR 提权了）
两者外部表现都是 121，别靠猜。

**当前状态**：VTR v0.4 起界面常驻显示「OpenXR 运行时」一行；运行时不是 SteamVR 时直接提示，
并区分三种 121（管道丢失 / 权限不足 / 运行时不对）。另有 Ctrl+Alt+Space 热键 PTT 兜底。
**下一步**：支持 VDXR 用户 —— 见 `VTR-Hermes-Multiruntime-2026-11-03.zip` 里的方案
（OpenXR Headless 后端 + 运行时自动选择），尚未实现。

## 6. OpenVR 后台应用的前提

- `VRApplication_Background` 能拿姿态的前提是 **SteamVR 在跑**，且通常需要有一个 scene app
  （VRChat）在提供 pose 更新。
- 如果 VRChat 走 OpenXR 直连（Virtual Desktop / ALVR / Quest Link），可能没有 SteamVR，
  此时界面会显示「未检测到头显」——这是预期行为，不是 bug。

## 7. 手柄按键读取（附加实验）

- 走的是 legacy `GetControllerStateWithPose`，在 SteamVR Input action 体系下部分设备/绑定可能返回空。
- 结论待实机记录；失败不影响空间手势主流程。

## 8. 未验证项（截至构建时）

- 全部 Windows 运行时行为（音频设备、OpenVR、UI）均未实机验证 —— 构建机是 Linux，只做了交叉编译。
- 双人真实通话、延迟数据、内存占用、CPU 占用全部待测。

## 9. 命名空间管道卡在 CLOSING（2026-11-03 21:57 事故）

**现象**：VTR 在 VR 里用着好好的，退出后再启动，无论 0.3 还是 0.4、普通权限还是管理员，
一律 `WaitNamedPipe SteamVR_Namespace ... (121)`。重启 SteamVR 后恢复。

**现场（证据包 `VTR-Incident-20261103-2157.zip`，已归档到 `docs/VTR-Incident/`）**

- `vrserver.exe` PID 5688 一直活着，`SteamVR_Namespace` 的服务端句柄存在，但
  `FILE_PIPE_LOCAL_INFORMATION.NamedPipeState = 4 (CLOSING)`、`CurrentInstances = 1`、
  `ReadDataAvailable = 4` —— 实例挂着 4 字节没读，既不恢复监听也不销毁。
- 同一时刻 `VR_ServerPipe_5688` 是好的。
- VTR 35680 退出时 vrserver 记 `Closing pipe 35680: VTR.PoC because it was broken from the other end`。
- 21:57:26 之后新建的 VTR（23420、29828）全部卡在 namespace 握手。
- WCT 遍历 vrserver 56 个线程未发现等待环 —— 但 WCT 对不支持的等待对象只返回单节点，
  **没检出死锁不等于没有死锁**。

**结论**：这是 SteamVR（vrserver 的 CSharedResourceNamespaceServer）侧的状态残留，
客户端无法修复。已建立的连接不受影响，**只有新建连接会失败**。

**VTR 的防御（v0.5）**

1. **不再反复敲门**：连续 4 次初始化失败即暂停自动重试，等用户决定；退避 1→2→4→8s。
2. **精确诊断**：用 `CreateFile` 区分管道状态 —— 231「实例存在但连不上（CLOSING）」、
   2「不存在」、5「权限不足」。`WaitNamedPipe` 分不出前两者，只会给 121。
3. **一键重启 SteamVR**：温和关闭 vrmonitor → 等 vrserver 退 → 不退就强杀 →
   `steam://rungameid/250820` 拉起（让 Steam 按自己的提权设置启动）→ 等 namespace 可连接 →
   自动恢复 VTR 初始化。会明确警告「中断当前 VR 会话」。
4. **干净退出**：`VR_Shutdown` 只由工作线程调用一次；`Stop()` 最多等 3 秒，
   超时也**不**在 UI 线程补一次 Shutdown —— 两个线程同时关会把客户端管道打成半关。
   同时停掉了每次重试都调 `IsRuntimeInstalled/IsHmdPresent` 的握手放大。
5. **界面三段分离**：运行时（ActiveRuntime）/ 客户端（OpenVR 已连接与否）/ 追踪（位姿有效）。

**仍未解决**：什么操作把 namespace 打成 CLOSING 尚未确定。怀疑与客户端握手期间被中断
（进程退出 / 强制结束 / 反复重试）有关，但没有直接证据。防御只能降低概率 + 提供恢复路径。

## 10. 能连上但双方听不到（2026-11-03 首次联调）

**现象**：两端都显示已连接，麦克风电平有反应，但彼此听不到。

**服务端已排除**：同一时刻用 LkProbe 在公网信令上发布 440Hz 正弦、另一进程订阅，
收到 330 帧 / 158400 采样，`RESULT=PASS`。中继链路没问题。

**客户端根因（已修，v0.7）**：

`AudioService.StopPlayback()` 会 `_remote.Clear()` 并销毁 mixer——这是换设备时的正常动作；
但 `StartPlayback()` 只新建 mixer，**没有把已有的远端流接回去**，而 `TrackSubscribed`
不会因为换设备再触发一次。于是：**任何一次音频设备切换 = 永久听不到对方**，
直到对方重新发布轨道。日志里设备被切了十几次，正好覆盖整个测试过程。

同时 `PushRemote()` 在缓冲不存在时直接 return，静默丢帧，连日志都没有。

**顺带发现**：LiveKit 服务端日志有
`participant closing ... reason: DUPLICATE_IDENTITY`（22:56:12）——
两人用了同一个呼号 `commander`，后进的把先进的踢了。

**修复**：

- 记住所有出现过的远端 id（`_known`），`StartPlayback` 重建 mixer 后逐个接回
- `PushRemote` 改为 `EnsureRemote()`，缓冲不存在就补建，不再静默丢弃
- 界面新增上下行统计：`↑帧数 有声N 峰值P ｜ ↓帧数 有声N 丢N`
- 音频页新增「测试扬声器」：走同一条 mixer 播 440Hz，确认设备/音量

**排查口诀**：

| 现象 | 位置 |
|---|---|
| ↑有声 不涨 | 发送侧（PTT 没开 / 麦克风选成虚拟设备） |
| ↑有声 涨、对方 ↓有声 不涨 | 传输（网络/房间/订阅） |
| ↓有声 涨但听不见 | 播放设备（选成 Steam Streaming / ToDesk 等虚拟声卡） |

## 11. 呼号冲突与成员可见性（v0.8）

**问题**：撞号只会表现为"连上了又被踢"，日志里是 `DUPLICATE_IDENTITY`，用户完全看不出来。

**现在**：

- 右侧新增「频道成员」列表：`▲ 呼号  发射中` / `· 呼号`，自己在末尾标「（你）」
- **连接前**先问服务端 `/api/room`（凭房间口令），若该呼号已在房间里 → 弹窗说明并默认「取消」，
  继续连接会踢掉对方（这是 LiveKit 的规则，同一呼号只能在线一个）
- 被动断开且发生在连上后 5 秒内 → 红字「连接被服务端断开：最常见原因是呼号重复」
- PTT 开着但 2 秒内没采集到声音 → 红字「麦克风可能选成了虚拟设备」
- 鉴权失败、连不上鉴权服务等错误同样显示在成员列表下方，不再只写日志

服务端接口（`vtr_token_api.py`）：`POST /api/room {"room","key"}` → 经 nginx 的 `/livekit/`
反代调 LiveKit `RoomService/ListParticipants`（roomAdmin 短期 JWT，60 秒）。

## 12. 偶发"有人说话没声音"：Math.Abs(short.MinValue)（v0.9.1 修复）

**症状**：朋友偶发说话没声音；本机一直正常。

**根因**：采样值等于 `-32768`（满量程负峰）时，`Math.Abs(short)` 会选中 `short` 重载并抛
`OverflowException: Negating the minimum value of a twos complement number is invalid`。
这个异常在两个位置各制造了一种"偶发哑掉"：

| 抛出位置 | 后果 | 日志特征 |
|---|---|---|
| `WaveInEvent.DataAvailable` 回调 | NAudio 停止录音，麦克风彻底哑，只有重新选设备才恢复 | `采集停止: Negating ...`（朋友 6 次） |
| 远端音频回调 | 异常冒到 `AudioStream` 的 catch，订阅流结束，之后再也听不到该参与者 | `远端音频流结束(VTR-xxx): Negating ...`（本机 2 次） |

时间对得上：朋友 21:45:50.267 采集停止，本机 21:45:49.983 订阅结束。

**修复（v0.9.1）**

1. 所有 `Math.Abs(short)` → `Math.Abs((int)x)`（采集、上行峰值、下行峰值、回环检测）
2. 采集回调整段 try/catch：单帧异常不再打死录音
3. 采集意外停止 → 500ms 后自动重开（非主动停止时）
4. 远端音频回调 try/catch：界面/播放层异常不再杀死订阅流
5. 已离开的参与者不再被 `PushRemote` 复活一条空缓冲

**教训**：热路径里任何可能抛一次的运算，最终都会在离抛出点很远的地方把整条链路弄死。

## 13. PTT 触发方式（v0.9.2）

原来只有"手柄靠近头显"一种。现在界面可选：

| 模式 | 语义 |
|---|---|
| 靠近头显 | 原逻辑（20cm 进 / 28cm 出 / 80ms 去抖） |
| 靠近 + 按住扳机 | 先按住扳机，再把靠近判定生效 —— 防误触 |
| 按住扳机 | 按扳机就发，不看距离 |
| 按住握持 | 握拳就发 |

- 扳机判定同时看数字按下位（k_EButton_Axis1）和模拟量 `rAxis1.x > 0.5`，
  因为部分手柄只在轴上报行程。
- 按键读取不再要求姿态有效：遮挡/瞬断时扳机仍可用。
- 界面页脚实时显示 `扳机 L0.00 R0.00 · 握持`，用来验证按键到底有没有读到。

**未验证**：legacy `GetControllerStateWithPose` 在 SteamVR Input 体系下能否稳定返回按键。
如果页脚扳机值一直是 0.00，就要改走 action 体系（需要 .act 绑定文件 + manifest）。

## 待定：频道切换（M2 的一半）

按键组合（握持+扳机）已经可读，但"频道"本身还没实现。两个模型：

- **A. 频道 = 独立房间**：真正隔离，实现简单；切换需要断线重连（~1s）。
- **B. 单房间 + metadata 标签**：切换瞬时，但音频仍在传输，等于没有隔离。
