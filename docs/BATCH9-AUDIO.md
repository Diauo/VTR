# 第九批：音频链路接通（语音 / PTT / 紧急静音 / Ducking）

前八批只通了控制面，声音一条线都还没接。这批把「能听见、能说话」做通。

## 1 连接媒体（进频道就真的进 Room）

`SessionController`（或当前负责 join 的类）在以下时机拉配方：

- 登录成功、`select-channel` / `join-channel` / `leave-channel` 之后
- 断线重连成功之后
- 定期校正（30 s 一次，仅比对 `version`，变化才重连）

配方来自 `ControlClient` 已有方法（`RecipeAsync`），按 `talk + listen + bindings` 调
`RoomVoice.ApplyRecipeAsync(specs, ...)`。

规则（沿用冻结口径，不得改）：

- 只有 `talk` 房 Unmute；`listen` 与 `bindings` 房只收
- 每房独立 `AudioSource` + `LocalAudioTrack`，不跨房复用
- 一帧麦克风同时推给所有「发=开」的房
- 接收按 `identity` 去重，同一人只播优先级最高的一路
- 单房连接超时 8 s；逐房退避 1/2/4/8/15 s
- 房间断开先清空引用再重连

## 2 麦克风采集与推帧

- `AudioService` 采集 48 kHz 单声道 20 ms 帧 → `RoomVoice.PushMicFrame`
- 仅在 `PttController.IsOn` 时推帧；未按 PTT 推零帧或直接不推（保持 `Mute`）
- 采集设备切换：`AudioService.SetInputDevice(index)`，失败回退系统默认并提示
- 底栏电平条取采集 RMS（-60…0 dB 映射到 0…1）

## 3 PTT 三条输入源

`PttController` 已实现三态（IDLE / TRANSMITTING / SAFE_OFF），把它接上：

- 键盘：按住配置键（默认 `Space`）→ `ManualPtt=true`；窗口失焦时只释放 KEYBOARD/MOUSE 源
- 鼠标：侧键可选（默认关闭）
- VR：手柄靠近头显（0.20 进 / 0.28 出 / 80 ms 去抖），或按 VR 页配置的组合键

每次 `PttController.State` 变化：

```
TRANSMITTING → RoomVoice.SetTalking(true)
IDLE / SAFE_OFF → RoomVoice.SetTalking(false)
```

SAFE_OFF（采集异常、设备丢失）必须在底栏红字显示原因，不允许静默。

## 4 紧急静音

- 底栏「紧急静音」按钮（已有控件）→ `PttController.ForceOff("manual")`
- 状态保持，直到再点一次；期间不响应任何 PTT 触发
- 触发时若正在发射，立即 `SetTalking(false)` 并在成员列表把自己标为「已静音」

## 5 Ducking

- `BgmDucking` 按「是否有远端语音」驱动：有人说话 → BGM 音量降到配置值，静音 300 ms 后恢复
- 只对 BGM 生效，不碰人声

## 6 状态显示

- 顶栏：`已连接` / `重连中` / `离线`
- 底栏：PTT 状态与原因、麦克风电平、已连接房间数（`talk 1 / listen 2 / bindings 1`）
- 成员列表：正在说话的成员用强调色电平条；自己发射时行首有标记

## 7 验收

- 两台客户端（或 49061 + 生产各一台）在同一频道：A 按 PTT，B 能听见，延迟 <300 ms
- 松开立刻停，无尾音；SAFE_OFF 时底栏红字给出原因
- 紧急静音后再按 PTT 无声，再点恢复
- 切输入设备后仍能发言，电平条有反应
- 断网 10 s → 顶栏「重连中」→ 恢复后不用重进频道
- `--render demo` 18 张不变；publish 0 error；空闲内存 ≤150 MB
