> 历史资料，已失效，仅用于回溯；实施遵循 [v1.3.1](../../../../design/VTR-Design-v1.3.1.md)。

# VTR 虚拟战术无线电 · 设计 v1.3

日期：2026-11-07。状态：设计定稿；实现差距与最小验证见 `docs/archive/history/docs/DESIGN-AUDIT-RESOLUTION.md`，定稿不表示开发完成。
依据优先级：终审修订指令 → v1.2.1 基线 → 功能矩阵及历史差异 → 最新源码事实。
本文未标“当前”的规则均为规范要求；源码现状单独给出文件行号。历史调查中的测试数量不作本版通过证据。

## 1. 范围与架构

VTR 面向 VRChat 战术通信，采用 Windows WinForms 客户端、OpenVR 输入、VTR Control Service、LiveKit SFU。
OpenVR 与多 Room 验证结论沿用基线；本轮没有重新进行硬件或容量实测。
客户端目标为 .NET 10；当前项目引用 Livekit.Rtc.Dotnet 0.1.4（`src/VTR/VTR.csproj:5`、`src/VTR/VTR.csproj:25`）。
服务端负责身份、频道授权、成员关系、唯一发射目标、处罚与播放权威状态；客户端负责输入、缓存、本地播放混音及状态展示。
管理客户端与 WebUI 共用同一服务端鉴权；不引入独立消息服务、审批流或 RBAC。

## 2. 身份与授权

三种身份方式：匿名、固定身份 Token、账户密码。身份方式不代表管理权。
服务器分别配置 `allow_anon`、`allow_token`、`allow_account`；全关则拒绝接入。
只读 `GET /api/server/info` 返回允许方式，客户端登录前查询并只展示开放项；这是本期待实现接口。
当前仅匿名分支读取启停设置，Token、账户分支直接验证凭证（`server/vtr_control.py:683`、`server/vtr_control.py:688`、`server/vtr_control.py:705`）。
记住登录使用当前 Windows 用户 DPAPI，自动登录失败回登录页，区分网络、认证、权限与会话过期。
当前安全存储与自动登录配置基础见 `src/VTR/Config/CredentialStore.cs:12`、`src/VTR/Config/CredentialStore.cs:55`、`src/VTR/Config/AppConfig.cs:99`。
账户改密、禁用 API 的交付不在本轮审计中认定完成；当前用户创建入口见 `server/vtr_control.py:1160`，其它自助生命周期能力待验证。

普通用户的频道授权只有 `listen` 与 `transmit` 两项产品语义：

| 权限/身份 | 规则 |
|---|---|
| listen | 可主动加入收听；广播主动进入要求认证 |
| transmit | 已加入频道可作为有效发射目标，PTT 可发声；无此权只能收听 |
| public voice | 匿名默认可听可说；受限频道匿名不可进入 |
| 认证用户 | 显式授权优先；无显式行的 public 频道默认可听可说 |
| 被动绑定听众 | 由已加入普通频道的绑定派生广播收听，不要求广播本身 listen |
| 服务器管理员 | 唯一管理身份，管理会话不替代广播播放所需的主动成员身份 |

当前权限默认与显式覆盖见 `server/vtr_control.py:379`、`server/vtr_control.py:383`、`server/vtr_control.py:388`；绑定只收签发见 `server/vtr_control.py:546`。
管理员采用现有管理员登录会话机制，校验有效期；客户端使用头、WebUI 使用 Cookie。
当前机制见 `server/vtr_control.py:987`、`server/vtr_control.py:1179`。
历史 `manage`、系统权限字段可为兼容保留，不能赋予普通用户任何管理能力，不为删除字段重建数据库。

## 3. 频道、成员关系与操作

频道类型只有 `voice` 与 `broadcast`；BGM 是广播频道能力。
普通频道可绑定多个广播源；同源 Room 去重，未绑定的广播不得凭本地配置获取 Token。
普通模式为多频道同时收听、唯一发射频道；没有加入频道时返回空配方。
广播频道允许多名认证成员同时进入、发言、协同控制播放，不设单人主持席位。
匿名不可主动进入任何广播，但可接收所在 public voice 绑定的广播语音及 BGM。
当前匿名主动进入拦截见 `server/vtr_control.py:506`；空配方与单 talk 结构见 `server/vtr_control.py:562`。

| 手势 | 服务调用 | 结果 |
|---|---|---|
| 双击普通频道 | select-channel | 加入并选为唯一发射目标；其它普通频道保留只收 |
| 右键普通频道：加入收听 | join-channel | 不改变发射目标 |
| 右键已加入：退出收听 | leave-channel | 移除关系；退出发射频道则清空发射目标 |
| 双击广播 | select-channel | 独占，只保留该广播成员关系 |
| 广播中双击普通频道 | select-channel | 自动退出广播并进入目标 |
| 广播中右键追加其它频道 | join-channel | UI 置灰，服务端拒绝 |
| VR 上一/下一 | select-channel | 在已加入且可发射的普通频道中切换；广播独占时禁用 |

当前操作入口见 `server/vtr_control.py:765`、`server/vtr_control.py:788`、`server/vtr_control.py:809`。
主动退出广播不恢复旧集合，需手动重新加入；失败回滚则恢复此次操作前的有效状态，两者语义不同。
切换应先校验认证、目标存在、进入及发射资格，再提交成员关系；无 transmit 时不得实际发布。
切换过程先停发，松开重按才可向新目标发声。
提交失败恢复数据库；外部 LiveKit 操作失败须补偿并核对连接状态。媒体连接失败应可见并恢复或明确降级，不能静默清空原收听集合。
当前校验先于清理，但清理中的外部移除结果未检查，媒体连接也晚于服务端提交（`server/vtr_control.py:775`、`server/vtr_control.py:490`、`src/VTR/Services/RoomVoice.cs:105`）；完整补偿待实现。

## 4. 配方与媒体

逻辑频道映射为 LiveKit Room；客户端仅接收服务端签发的配方与短期 JWT，不持有 API Secret。
配方含 `version`、`txChannelId`、`talk`、`listen`、`bindings`、`channels`、`exclusive`、`muted`。
各 Room 的发布能力由服务端授权；绑定和非发射频道只收；全局禁言使所有频道不可发布。
当前签发点见 `server/vtr_control.py:538`、`server/vtr_control.py:560`、`server/vtr_control.py:565`、`server/vtr_control.py:572`。
麦克风采集一次，PTT 控制唯一发布轨道；接收按频道音量、本地 BGM 与提示音混音。
发射端无线电话音色、接收端本地静电/尾音、人级去重为验收目标；本轮未核实 DSP/尾音完整性，标待验证。
当前远端 key 是频道与 identity 组合，不能据此认定人级去重完成（`src/VTR/Services/RoomVoice.cs:140`）。

配方版本由服务端生成，在有效配置、成员、发射目标或权限/处罚实际改变时单调增加；相同状态查询保持版本。
JWT 续签与配方内容版本分离；仅续签不重建所有连接，需保证重连使用有效凭证。
客户端忽略较旧版本，重复状态幂等应用。当前每次生成毫秒时间戳（`server/vtr_control.py:542`、`server/vtr_control.py:576`），需修订。
HTTP 配方轮询目标为正常网络 ≤3 秒校正；不能把定时器周期当硬延迟保证。
当前成员/配方约 3 秒、BGM 约 2 秒轮询且共享操作锁（`src/VTR/MainForm.cs:217`、`src/VTR/MainForm.cs:221`、`src/VTR/MainForm.cs:242`），实际延迟待测。

## 5. 管理与处罚

频道创建/修改/删除、成员授权、用户及服务器配置、全局禁言、移出服务器、封禁、强制移动、音频上传/删除全部只允许服务器管理员。
每个管理 API 最终执行统一管理员校验；旧字段、客户端隐藏按钮均不能代替此检查。
管理员在广播外可上传/删除与执行其它管理动作；播放控制仍须主动进入广播。
管理请求返回已提交结果及外部执行失败信息，界面不能在失败时先报成功。

| 操作 | 作用范围与结果 |
|---|---|
| 全局禁言/解除 | 跟随用户主体，全部频道生效，不影响收听、加入、退出及选择；本人显示“被禁言”，不弹模态 |
| 移出服务器（不封禁） | 移除当前媒体连接与目标会话，允许重新登录；kick 的 hours=0 |
| 封禁 24 小时 | 移除当前媒体连接并阻止该主体在期限内新接入；需确认范围、时长、匿名限制 |
| 强制移动 | 先停发、校验目标进入边界、替换成员关系，再由客户端重连；5 秒内完成或明确移出/失败 |

禁言主体为认证 user_id，匿名优先设备组合指纹，缺失则退化为会话 identity；不按频道存。
当前表和主体实现见 `server/vtr_control.py:185`、`server/vtr_control.py:347`。
当前禁言立即更新仅目标会话的已加入 Room；同主体其它会话的即时停发仍需补齐（`server/vtr_control.py:1057`）。
解除禁言后检查主频道轨道，必要时重新发布，PTT 保持 OFF，要求新的主动触发；恢复 canPublish 不等于恢复旧轨道。
当前仅服务端更新发布权限，客户端可因配方发布能力变化重建 Room；完整 SDK 撤轨后的行为待验证（`server/vtr_control.py:1061`、`src/VTR/Services/RoomVoice.cs:67`、`src/VTR/Services/RoomVoice.cs:120`）。

撤权/处罚应立即处理当前连接，并禁止不再具备资格者获得新 JWT；禁言者仍可获得只收 JWT。
须对同主体所有活动会话执行、对每次配方签发重新验证有效 listen/绑定/封禁与身份状态。
当前 get_session 只检查存在及闲置过期，已有成员配方未重新过滤 listen；授权写入未即时撤媒体（`server/vtr_control.py:424`、`server/vtr_control.py:531`、`server/vtr_control.py:1151`），待实现。
短 TTL 建议初始 120 秒并验证续签和重连；当前默认 1800 秒，可由环境覆盖（`server/vtr_control.py:51`、`server/vtr_control.py:79`）。
自托管不承诺 RemoveParticipant/UpdateParticipant 使旧 JWT 立即永久失效；TTL 约束过期前再接入窗口，不自动终止已建立连接。
实际部署版本、旧 JWT 重放及权限更新导致撤轨行为待验证；记录签发时间、到期时间、处罚时间、重放和到期后连接结果。
技术核对入口：[Token 规则](https://docs.livekit.io/frontends/reference/tokens-grants/)、[参与者管理](https://docs.livekit.io/intro/basics/rooms-participants-tracks/participants/)。

匿名指纹只是尽力防重复，不能保证严格 24 小时禁止某自然人重入。
当前组合为规范化 MAC 与硬件序列号哈希，任一变化可绕过、缺任一分量不生成指纹（`server/vtr_control.py:332`）。
管理员必须看到此限制；不静默增加侵入性硬件采集，不记录明文硬件标识。

## 6. BGM 权限、权威状态与同步

播放列表状态及文件读取允许具有广播进入资格或经当前绑定收听的会话；只读不授予控制权。
当前读取与下载门禁见 `server/vtr_control.py:862`、`server/vtr_control.py:876`、`server/vtr_control.py:921`。
播放、停止、切曲、循环控制必须同时满足：已认证、目标是广播、仍有进入资格、当前活动会话在 session_channels 中有主动成员关系。
不能用 LiveKit 在线列表代替该条件，因为同 Room 包含被动听众。仅有资格而未进入者、绑定听众不得控制；管理员亦同。
当前 playback_set 仅检查进入资格，未检查成员关系（`server/vtr_control.py:949`），待实现。
音频上传/删除只允许服务器管理员，不要求管理员先加入广播。
文件经 HTTPS 下载、按内容哈希复用；校验大小及下载哈希，不接受任意外链。
当前上传限 40 MB 并计算 SHA-256（`server/vtr_control.py:893`、`server/vtr_control.py:902`）；客户端下载仅按大小命中缓存，完整哈希验证待补（`src/VTR/Services/BgmService.cs:143`、`src/VTR/Services/BgmService.cs:148`）。

每广播频道有一个权威播放状态，同一时刻只播一路；多个广播可独立本地混音。
服务端每频道串行提交，后提交命令生效，持久化单调 `revision`；停止也必须保存新修订，不能丢失停止事件的顺序信息。
仅真正状态变化增加 revision；回执、HTTP 查询与数据包返回同一已提交快照，禁止分别重新取 startedAt。
字段约定：`channelId/revision/status/assetId/startedAt/offsetMs/loop/by/serverTime`。
时间 `startedAt/serverTime` 为 Unix 秒（可带小数），`offsetMs` 为毫秒；status 为 playing/stopped，停止时 assetId=null。
客户端按服务端时间估计时差，定位当前进度；偏差超过 300 ms 时纠正。缓存未命中显示缓冲，下载后从当前进度开始。
当前按本机 UTC 计算并以 300 ms 阈值追帧，未校准时差（`src/VTR/Services/BgmService.cs:111`、`src/VTR/Services/BgmService.cs:116`），同步精度须实测。

服务端提交后通过 LiveKit RoomService.SendData，topic=`vtr.bgm.state`，reliable，发送到该广播 Room（主动成员及绑定听众）。
包中只放控制状态，不放文件、密钥或 JWT；发送失败不回滚已提交状态，回执说明通知失败，HTTP 校正恢复。
客户端订阅数据事件，仅应用经验证的服务端来源；限制普通客户端 canPublishData，伪造包不得生效。
较旧/重复 revision 忽略；异步下载与旧播放器回调也必须核对当前频道及 revision，防止旧请求完成后覆盖新曲。
界面以服务端回执/新快照为准，不永久乐观提交。
首次加入、重连、周期校正均通过 GET /api/channels/{cid}/audio；可靠包不是离线队列。
正常连接、素材已缓存时切曲目标 ≤1 秒；未缓存、断网及通知丢失按缓冲或轮询恢复，不作普遍 1 秒保证。
当前服务端播放写入无通知，两个客户端类未订阅 DataReceived，故数据消息链路待实现（`server/vtr_control.py:956`、`src/VTR/Services/RoomVoice.cs:85`、`src/VTR.PoC/Services/LiveKitVoiceService.cs:65`）。
SDK 0.1.4 的接收事件签名、服务端来源识别和 canPublishData 默认值待验证，不把其它语言 SDK 示例当已验证能力。
协议依据：[SendData](https://docs.livekit.io/reference/other/roomservice-api/#senddata)、[可靠包边界](https://docs.livekit.io/transport/data/packets/)。

Ducking 仅由对应广播频道的有效语音触发该广播 BGM，含该广播内本地发射；普通战术频道讲话不压低全部广播音乐。
默认压低约 −12 dB，结束平滑恢复，可关闭；跨频道本地语音优先策略不在本期默认规则内。
当前任意远端 700 ms 内有声或本地 PTT 会压低所有 BGM，需按广播来源拆分（`src/VTR/MainForm.cs:65`）。

缓存位于用户本地目录，按哈希去重，默认 200 MB，服务器下发上限；上限针对共享缓存总量而非每实例各算。
必须保护正在播放的文件及新播放准备中必需文件；其余按 LRU 与活动优先级淘汰，不保护整个播放列表。
保护文件导致超限时显示占用和原因，不擅自扩大上限；素材消失或无引用时清理不能误删仍播放文件。
当前 TrimCache 保护整个 Assets 列表，保护集合未显式包含其它实例当前曲目，需修订（`src/VTR/Services/BgmService.cs:159`）。
缓存占用、文件数、大小、手动清理应可见；当前诊断呈现完整性待验证。
预取与 30 天过期清理延后，不纳入本期必须交付。

## 7. 输入、安全与恢复

PTT：IDLE → 有效触发/稳定门控 → TRANSMITTING；释放回 IDLE。
紧急静音优先于手动 PTT，手动 PTT 优先于 OpenVR 手势；失追、权限失效、断线、退出、换设备均安全关麦。
Windows 失焦只清除依赖焦点的键鼠按住状态，不中断后台 OpenVR 手势；手动释放不应误清有效手势状态。
当前 OnDeactivate 调用 ForceOff，后续输入更新可能重新打开；不能据此认定后台手势无中断（`src/VTR/MainForm.cs:493`、`src/VTR/MainForm.cs:497`、`src/VTR/MainForm.cs:64`）。
切台、恢复连接、解除紧急静音或禁言之后均要求释放再触发，避免按住状态自动续发。
映射为无键/扳机/握持/组合四槽 × 无/PTT/上一/下一，左右手独立开关；预设与编辑器沿用基线，实机验收待做。
切台播报仅本地输出，五档反馈与本地简称覆盖，不进入上行；当前简称调用见 `src/VTR/MainForm.cs:190`。

连接状态为 Disconnected/Connecting/Connected/Reconnecting/Degraded；单 Room 故障不拖累其它频道。
SDK 重连配合应用退避；恢复监听与音量，PTT 保持 OFF。退出依次停发、断房、释放设备。
当前单房 8 秒超时、重试与初始轨道静音见 `src/VTR/Services/RoomVoice.cs:54`、`src/VTR/Services/RoomVoice.cs:105`、`src/VTR/Services/RoomVoice.cs:127`、`src/VTR/Services/RoomVoice.cs:169`。
HTTPS/WSS 保护控制与信令，日志不记录完整 Token、密钥、原始音频或硬件标识；生产配置待验证。

## 8. UI 与七张草图

深色自绘 WinForms，Lobby/VR 两工作区，事件抽屉与设置、输入、频道编辑、BGM、成员管理模态。
草图仅提供视觉方向；有效功能以本设计和更新后的 FEATURE-MATRIX 为准。

| 页面 | 内容与边界 |
|---|---|
| UI-01 登录 | 地址、连接测试、呼号、允许的认证方式、安全记住、自动登录与分类错误 |
| UI-02 大厅 | 普通频道/广播分组、只查看详情、双击发射、右键加入/退出、绑定状态、在线成员、独立音量、软容量提示 |
| UI-03 VR | 当前发射目标、监听列表、上一/下一、手动 PTT、紧急静音、跟踪状态；禁言直接显示于按钮 |
| UI-04 输入 | 四槽映射、左右手独立、距离迟滞、消歧、预设、实时测试、本地播报 |
| UI-05 频道管理 | 仅服务器管理员；名称/类型/访问/绑定/描述/标签、用户 listen/transmit 授权 |
| UI-06 广播/BGM | 多名主动广播成员与共用播放列表；被动听众仅状态；主动成员可播放控制，管理员可上传删除 |
| UI-07 成员处置 | 仅服务器管理员；全局禁言/解除、移出服务器（不封禁）、封禁 24 小时、强制移动及处罚记录 |

不展示编制角色、远端设备状态、精确收听人数；不把媒体 Room 在线者全部标为主动广播成员。
禁言不弹模态，解除不自动开麦；封禁确认必须说明服务器范围、持续时间及匿名限制。

## 9. 部署与容量

部署使用公网可达的 Control HTTPS 与 LiveKit 信令/媒体入口；密钥只存服务端。
LiveKit ICE/UDP 范围模式按 participant 连接规划，UDP Mux 可复用单端口；不能按 Room 数推算端口池。
同一客户端加入多个 Room 要计为多条连接；实际防火墙、NAT/TURN 与端口配置需现场核对。
依据：[Ports and firewall](https://docs.livekit.io/transport/self-hosting/ports-firewall/)。实际 LiveKit 二进制版本与部署配置本轮未取得，待验证。
60–80 人公开频道保留 softLimit 提示和端点、带宽、CPU、内存观测；资源不足可能延迟或掉话。
不新增强制发言人数限制，不将指定 80 人压力测试作为本期通过门槛；发生实际性能问题再优化。
当前 softLimit/online 下发基于活动会话关系计数，不是精确广播听众数（`server/vtr_control.py:400`、`server/vtr_control.py:419`）。
发行采用自包含 win-x64；7z ≤50 MB 为目标、ZIP 为备选，旧体积数字不作本轮实测。
内存按空载 B 与每 Room 增量记录，基线目标单 Room ≤B+30 MB、三 Room ≤B+75 MB；实测数据和环境同时留档。

## 10. 验收与阶段

以下均是验收要求或待验证项，本轮只审查文档与源码，没有运行这些业务测试。

| 编号 | 场景及判定 |
|---|---|
| T01 | 匿名呼号登录 public voice，可听可说，受限及广播主动进入拒绝 |
| T02 | 固定身份 Token 只能获得合法授权；撤销拒绝新签发，另记录旧媒体 JWT 残留窗口 |
| T03 | 账户登录登出及会话失效；改密/禁用能力未验证不计已完成 |
| T04 | 三频道同听，只有唯一有效发射目标收上行 |
| T05 | 按住切台先停发，新频道必须松开重按 |
| T06 | 容量风险说明与条件性诊断；不要求固定人数压力场景作为门槛 |
| T07 | 篡改本地频道配置不能获得非法 Token |
| T08 | 撤权立即处理现有连接、禁止新签发；正常配方校正目标 ≤3 秒，记录旧 JWT 重放 |
| T09 | 移出立即断当前会话；hours=0 可重进，24h 封禁按主体拒绝新签发，记录自托管 JWT 限制 |
| T10 | 全局禁言不影响听及切台；合法强制移动 ≤5 秒完成或明确失败/移出 |
| T11 | 断网恢复监听，PTT OFF 且需重新触发 |
| T12 | 失追安全关麦；VRChat 前台 OpenVR 仍可发，键鼠按住失焦停止 |
| T13 | 1/2/3/5 Room 性能可复现记录 |
| T14 | 干净 Windows 自包含启动、音频与 SteamVR 正常 |
| T15 | 对应广播语音压低对应 BGM，普通战术语音不压低全部 BGM |
| T16 | 未绑定/未授权广播不得签 Token 或下载素材 |
| T17 | 多绑定各自可听，同源只连接一次 |
| T18 | 绑定变更正常网络目标 ≤3 秒校正，失败可见 |
| T19 | 限时授权到期停止新签发并移除当前非法连接；旧 JWT 边界单独记录 |
| T20 | 会话任何时刻唯一有效发射频道 |
| T21 | 同 identity 多源人级去重，按优先级单路输出，待实现/验证 |
| T22 | 预热 BGM 同步偏差 ≤300 ms；晚加入从当前进度播放，含本地时钟偏差场景 |
| T23 | 三名主动广播成员并发切曲，后提交生效；缓存命中目标 ≤1 秒，旧/重复/下载晚到均不回退 |
| T24 | 仅管理员上传/删除，无需开启 WebUI；广播外管理员可管理素材 |
| T25 | 共享缓存按服务器上限淘汰，不删正在播放文件，保护超限显示原因 |
| T26 | 广播独占、双击普通频道自动退出；右键追加拒绝；失败补偿与正常主动退出分别验证 |
| T27 | 同用户多会话全局禁言即刻停发，之后全频道只收；解除必要时重发布但 PTT OFF |
| T28 | 双击选发射、右键加入/退出、VR 已加入切换、空配方正常 |
| T29 | 匿名不控制广播 BGM，可经绑定收听 |
| T30 | 组合指纹匹配尽力封禁，变化及缺失如实降级，不承诺严格人级 24h |
| T31 | 匿名/无广播 listen 者经有效绑定得到只收 Token 和 BGM |
| T32 | 有资格未进入、被动听众、广播外管理员均不能切曲；主动认证成员可控；历史 manage 不放行 |
| T33 | 软上限下发/提示，超员不阻止加入 |

R01/R02 映射 T24/T27 的普通会话管理拒绝（覆盖全部管理 API）；R03→T32；R04→T23/T17；R05→T12；R06→T26；R07→T27；R08→T23；R09→T08/T09；R10→T28/T29/T31。
M0 完成本次文档审计；M1 收敛管理鉴权、签发及处罚；M2 修成员事务、配方版本与 UI；M3 修输入安全及实机验证；M4 完成 BGM 通知、并发、缓存；M5 执行相关验收并记录限制。
WebSocket /api/events、maxTransmitters/忙音、紧急广播、OSC、预取/30天清理保持延后；不新增模板、批量处罚或远端硬件遥测。
最小代码修改清单与依赖顺序统一列在销项表末尾，本轮不执行代码修改。
