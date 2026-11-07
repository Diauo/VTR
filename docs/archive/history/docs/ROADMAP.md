> 历史资料，已失效，仅用于回溯；实施遵循 [v1.3.1](../../../design/VTR-Design-v1.3.1.md)。

# VTR 路线图

**当前基线**：v0.4.0（SteamVR / OpenVR 单后端）

## 已定方向（2026-11-03 指挥官决定）

先只做 SteamVR 路径。VRChat 的 VR 模式走 SteamVR 运行时，这条链路已经实机打通；
VDXR 多运行时支持**留档，不立项**，等社团真有人切不了运行时再启动。

---

## M0 · 实机验收（进行中）

v0.4 需要指挥官在真机确认四件事，后面所有功能都建立在这条链路上：

1. 「OpenXR 运行时」显示 SteamVR，绿色
2. 手柄靠近头显 → 发射灯亮；离开 → 灭（20cm / 28cm 迟滞）
3. 两台机器双向语音，音质与延迟可接受
4. 内存占用、CPU 占用记录到 `docs/archive/history/PERFORMANCE.md`

## M1 · 一键加入（已完成，v0.6）

客户端带「房间 + 呼号 + 口令」自动换 token，启动即连。服务端 `server/vtr_token_api.py`
（systemd `vtr-token` @127.0.0.1:49033，frp 暴露 49033）。
原计划「后端加 /api/vtr/token」改为独立 sidecar，避免动 voicelobby 生产容器。

原始需求记录：

- 后端加 `POST /api/vtr/token`：用 LiveKit API key 现场签发，绑定房间 + 呼号
- 客户端界面只留「服务器 + 房间 + 呼号 + 口令」，点一下就进
- 口令保护（避免公开可领），一房一口令
- 风险：碰生产容器 `voicelobby-backend-1`，改配置必须先备份并等批准

## M2 · 无线电语义（纯客户端，建议先做）

这是「虚拟战术无线电」和普通语音聊天的分界线。现在只是"距离触发 PTT 的语音房"。

- **半双工单信道**：同一时刻一人发射，其他人收听；后来者按 PTT 得到忙音（busy tone）
- **抢占规则**：按优先级/时长；简单版先做"先到先得 + 忙音提示"
- **频道**：至少两个频道（如 指挥网 / 小队网），热键切换，切换有音效
- **音效**：开/关 PTT 的 click、忙音、切换频道提示音（本地播放，不经过 RTC）
- **呼号**：界面上显示谁在发射（LiveKit participant metadata）

## M3 · VR 内反馈（VRChat OSC）

用户在 VR 里看不到桌面窗口，这是 VTR 最大的可用性缺口：

- VRChat OSC（UDP 9000）→ `/chatbox/input` 显示「📻 TX · 指挥网」或「RX · 灰狼」
- 或推 avatar parameter，让模型上的小灯亮起来
- 可选：头顶 HUD 式语音提示（TTS 或预录音效）

## M4 · 工程化

- 体积：现在解压 138 MB / 单文件 131 MB，需要裁剪（trimming、去掉未用程序集）
- 断线重连、设备热插拔、SteamVR 重启后自动恢复
- 自动更新（社团成员不会手动换包）
- 崩溃日志一键导出

---

# 附：VDXR / 多运行时（留档，不立项）

结论来自 `VTR-Hermes-Multiruntime-2026-11-03.zip`，已归档到 `docs/VTR-Multiruntime/`。

**已验证事实**

- VDXR 的扩展表包含 `XR_MND_headless`（version 3）；SteamVR 1.25+ 也支持
- `openxr_loader.dll` 在 SteamVR 目录里就有：`SteamVR\bin\win64\`（Khronos 通用 loader，Apache-2.0）
  加载哪个运行时由 `HKLM\SOFTWARE\Khronos\OpenXR\1\ActiveRuntime` 或 `XR_RUNTIME_JSON` 决定
- headless 会话要点：光启用扩展不够，`xrCreateSession` 必须**不带任何 XrGraphicsBinding**，
  运行时才会建不碰显示的会话

**未验证的关键问题（立项前必须先解决）**

VDXR 下，VRChat 已经在 VR 里运行时，第二个进程能否再建一个 headless 会话并拿到手柄位姿？
能 → 方案成立；不能 → 这条路直接死，省掉后续几天。

**探针设计（30 分钟级）**

1. Python 3.11 + ctypes（PC 上已有），不改 VTR 主程序
2. 指定 `XR_RUNTIME_JSON` 指向 VDXR 的 manifest，避免切换系统运行时
3. 建 instance（启用 XR_MND_headless）→ xrGetSystem → 无 graphics binding 建 session
4. 建 action set + simple controller 绑定 → xrSyncActions → xrLocateSpace 读手柄位姿
5. 分两次跑：VRChat 未启动 / VRChat 正在 VR 中

**若通过后的实现路线**

- `ITrackingProvider` 接口拆出（SteamVrProvider 现有实现 / OpenXrHeadlessProvider 新建）
- headless 必须在**独立 helper 进程**里跑：OpenXR session 生命周期绑进程，
  崩了不能带走语音；主进程通过管道读位姿快照
- 自动选择：读 ActiveRuntime → SteamVR 走 OpenVR，其余走 OpenXR headless，失败回退热键
