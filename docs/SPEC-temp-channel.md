# VTR 临时频道：修复卡死 + 提示音

## 背景

VTR 是 WinForms + LiveKit 的战术无线电客户端，仓库就是当前目录。

临时频道机制：按住 VR 按键 → 发射目标切到配置的"临时频道"；松开 → 切回按住之前的频道。
设计意图保持不变（**按住进入、松开结束**），要修的是实现缺陷，以及补上缺失的提示音。

## 任务一（必须）：修掉"临时频道卡死"

### 现象
快速触发两次临时频道后，发射目标固定停在临时频道，再也不回原频道。

### 根因（已定位，不要重新猜）
`src/VTR/Services/ChannelBorrowPump.cs` 的 `Borrow(channel, actualTx)` 在
`if (!Borrowed) RevertTarget = actualTx;` 这里记录"归还目标"。
调用方 `src/VTR/MainForm.cs` 的 `OnTemporaryChanged` 传的是 `app.TxChannelId`。

快速按两次的真实时序：

1. 按下 #1：`actualTx = "指挥"` → Home = "指挥"，Desired = "后勤"，泵发起 select("后勤")
2. 松开 #1：Desired = "指挥"，泵登记 rerun，开始归还 select("指挥") —— **尚未完成**
3. 按下 #2：此时 `app.TxChannelId` 仍然是 "后勤"（借用已落地、归还没落地）
   → `Borrowed == false`（上一步 Release 已清） → **Home 被覆盖成 "后勤"**
4. 松开 #2：Desired = "后勤" → 归还到"后勤" → 永久卡在临时频道

`app.TxChannelId` 是异步状态，滞后于 Desired。用它当"家"的来源，在快速操作下必然被污染。

### 要求的修法：Home 粘性，直到归还真正落地

改 `ChannelBorrowPump` 的状态机：

- 保留一个 `Home`（原 `RevertTarget`）语义，但**生命周期独立于 Borrowed**：
  - `Borrow()`：只有当 `Home == null` 时才记录；`Home != null`（上一轮归还尚未落地）时**复用现有 Home，不读 actualTx**。
  - `Release()`：`Borrowed = false; Desired = Home;` —— **不要清空 Home**。
  - Home 只在"归还已确认落地"时清除：泵发现 `Desired == Home && 实际 == Home` 之后清 `Home = null`。
  - `Reset()` 清空全部（退出登录用）。
- `PumpAsync` 的收敛循环继续用 rerun 合并并发请求（现有实现保留）。
- 提供 `bool IsSettled`（Home 已清空且不在借用中）供测试与 UI 使用。

再改 `MainForm`：

- `OnTemporaryChanged(channel)` 保持三行内的薄封装，不要重新引入本地字段。
- **手动切台必须放弃借用状态**：`SelectAsync()` 开头调用 `borrow.Release(); borrow.Reset();`
  （用户主动选了别的频道 = 明确的离开临时状态意图），否则未落地的 Home 会把用户拽回去。
  注意顺序：`Reset()` 会清 Home，这正是不希望再自动归还。
- **不要**在 `ApplyRecipeAsync` 里碰借用状态。

### 必须补的回归测试
文件 `tools/AudioWiringCheck/Program.cs`，已有 `ChannelBorrowPump` 测试块，照它的风格补充。
`select` 用可控 `TaskCompletionSource` 挂起，精确复现上述时序：

1. **快速双击不污染 Home**：按下→松开(归还挂起)→再按下→松手，最终实际频道必须回到最初的"指挥"。
   这是本次的核心回归用例。
2. **Home 落地后才清除**：归还完成后 `IsSettled == true`、`Home == null`。
3. **连续两个不同临时频道**：借用 A → 借用 B → 松开，必须回最初的频道。
4. **手动切台清状态**：借用中调用 `Reset()`，之后松手不得再发归还包。
5. 保留现有 84 条断言，不得删除。

## 任务二：临时频道提示音

两个来源都要支持，优先级：每频道固定短音 → 未配置则走通用换台播报。

### 配置（`src/VTR/Config/AppConfig.cs`）
```
temp_sounds={"<channelId>":"<sound>"}     # 每频道固定音；sound 是内置名或 .wav 绝对路径
temp_feedback=0|1                          # 0=关闭  1=开启（默认 1）
```
解析与写回照 `short_names` / `temporary_channels` 现有写法，保持同样的容错（坏 JSON 不崩溃，回退默认）。

内置音名与素材已在 `src/VTR/Resources/sounds/` 生成好，随程序分发：
```
ding.wav   pop.wav   buzz.wav   click.wav   radio.wav
```
部署时它们在程序目录的 `data/sounds/` 下（参照现有 `data/vr/` 的拷贝逻辑）。

### 播放（新增 `src/VTR/Services/ChannelSounds.cs`）
- `void Play(string? sound, int feedbackMode, string shortName, string fullName)`：
  - `temp_feedback == 0` → 直接返回，不发声。
  - `sound` 非空 → 解析成 wav 路径并播放；**播放失败必须回退到通用播报，不能静默**。
  - `sound` 为空 → 走通用播报，直接复用现有 `ChannelAnnouncement` + `ChannelFeedback` 的逻辑与播报档位
    （即 `config.Feedback`：0关/1提示音/2简称/3全名/4提示音+简称）。
- 播放用 `System.Media.SoundPlayer`（已在 .NET 里，不加新依赖）。
  路径解析顺序：绝对路径存在就用它；否则 `data/sounds/<name>.wav`；再否则 `data/sounds/<name>`。
- **绝不进麦克风帧**：只走本机扬声器。VTR 的音频链路是 LiveKit，提示音不得混入 `audio.FrameReady`。
- 连续播放要能打断上一条（`SoundPlayer.Stop()` 先调），快速按两次不能叠音。

### 接线（`MainForm`）
- 换台播报已有 `AnnounceChannel(id)`，临时频道另外走 `ChannelSounds.Play(...)`。
- **区分方向**：进入临时频道播一次，退出（回到 Home 落地）也播一次，但退出播的是**回到的频道**的提示音/名称。
  不要在同一时刻播两条（借用落地时会触发一次 recipe 更新，别重复播）。
- 借用过程中因为 recipe 刷新产生的重复调用要抑制：相同目标频道在 300ms 内只播一次。

## 验收清单（做完逐条自查并报告）
- [ ] `dotnet build src/VTR/VTR.csproj -c Release` 0 error 0 warning
- [ ] `dotnet run --project tools/AudioWiringCheck -c Release` 全绿（≥ 原有 84 条 + 新增）
- [ ] `dotnet run --project tools/ClientStateCheck -c Release` 全绿
- [ ] `dotnet run --project tools/UiLayoutCheck -c Release` 全绿（166445 条，0 失败）
- [ ] 新增 5 条泵测试，其中"快速双击不污染 Home"必须能抓住原 bug
- [ ] 无新增 NuGet 依赖
- [ ] 不修改 `src/VTR/Resources/vr/` 下任何文件

## 硬约束
- 不要动 VR 动作层/绑定（`Resources/vr/**`、`VrActionInput.cs`、`VrSnapshot.cs` 的既有字段形状）。
- 不要改 `InputMapping` 的按键判定语义（摇杆/扳机/握持可组合是刻意设计）。
- 提示音只走本机扬声器，**任何情况下不得进入麦克风帧**。
- 代码风格跟随现有文件：中文注释解释"为什么"，不用 `var` 以外的花哨语法。
- 注释不要写"修复了xxx bug"这类流水账，写清楚约束与原因。
