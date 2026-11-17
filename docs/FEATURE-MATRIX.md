# VTR UI 功能矩阵 · v1.3.1

日期：2026-11-12（本版补「代码位置」列，指向当前真实文件；交互要求与状态描述沿用 2026-11-07 版）。遵循唯一规范 [VTR-Design-v1.3.1](design/VTR-Design-v1.3.1.md)，本表替换旧草图逐控件推断清单。
七张草图保留布局、深色视觉与 Lobby/VR 双工作区方向；草图中的每个按钮不构成实施承诺。
“已有基础”只表示引用代码存在，不等于端到端验收通过；未逐项核实的绘制、硬件和运行行为均为待验证。
当前实施现状与验证结论以 [STATUS](STATUS.md) 为准。

## UI-01 · 登录与服务器连接

参考：[草图](../UI-Dev/VTR_UI草图_1_登录.png)。入口独立于登录后的两工作区。

| 功能 | v1.3.1 交互/状态要求 | 当前代码证据与状态 | 代码位置 |
|---|---|---|---|
| 地址、呼号、连接测试 | 地址不可达、认证失败、权限不足、会话过期分开显示；未连通不得伪报成功 | 界面具体呈现待验证；服务端呼号规范化 | `src/VTR/UI/PrototypeScene.cs`（登录弹窗）、`src/VTR/UI/SessionController.cs`、`server/vtr_control.py` |
| 匿名/Token/账户 | 只展示服务器允许方式；全关拒绝；客户端隐藏之外服务端仍校验 | 三种认证及开关已实现 | `src/VTR/UI/SessionController.cs`、`src/VTR/Services/ControlClient.cs`、`server/vtr_control.py` |
| 记住与自动登录 | 当前Windows用户安全存储；失败回登录；匿名不存秘密 | DPAPI 存储，无明文落盘 | `src/VTR/Config/CredentialStore.cs`、`src/VTR/Config/AppConfig.cs` |
| 管理员同一身份 | 正常账户/Token登录一次后按服务端isAdmin显示入口；WebUI同库同判定 | 统一身份已实现（init-admin + 角色同步 isAdmin） | `server/vtr_control.py`、`src/VTR/UI/SessionController.cs`、`src/VTR/UI/AdminActions.cs` |
| 空/加载/失败 | 初始可编辑、测试进行中防重复、失败保留非秘密输入 | 呼号首启对话框已实现；复制按钮未接线 | `src/VTR/UI/PrototypeScene.cs`、`src/VTR/MainForm.cs` |

## UI-02 · 通信大厅与本机设备

参考：[草图](../UI-Dev/VTR_UI草图_2_频道界面+设备选择.png)。保留左侧频道/广播分组、中部详情与在线成员、右侧本机设备方向。

| 功能 | v1.3.1 交互/状态要求 | 当前代码证据与状态 | 代码位置 |
|---|---|---|---|
| 频道查看 | 单击只查看；显示描述、访问类型、收听/发射资格、唯一发射标识及绑定广播状态 | 频道列表来自真实 /api/channels（含 canEnter） | `src/VTR/UI/PrototypeScene.cs`、`src/VTR/Services/ControlClient.cs` |
| 双击频道 | 普通频道加入并选唯一发射；其它普通频道只收；广播独占 | 双击=join+select 已接真数据 | `src/VTR/MainForm.cs`、`src/VTR/UI/SessionController.cs` |
| 右键加入收听 | 不改变发射目标；广播中追加其它频道置灰且服务端拒绝 | 右键菜单 join-listen 已实现 | `src/VTR/MainForm.cs`、`src/VTR/UI/ShellState.cs` |
| 右键退出收听 | 已加入项唯一退出入口；退出发射频道清目标 | 已实现 | `src/VTR/MainForm.cs`、`server/vtr_control.py` |
| 操作失败 | 原状态恢复或明确降级，媒体失败不静默丢旧收听 | 服务端拒绝带原因，客户端 Toast | `src/VTR/UI/SessionController.cs`、`server/vtr_control.py` |
| 在线成员 | 呼号、在线/发声状态 | 成员来自 /api/session/members + 本机接收电平 | `src/VTR/UI/LiveShell.cs`、`src/VTR/MainForm.cs` |
| 软容量提示 | 超softLimit提示，不阻止加入 | 字段已接，绘制见频道行 | `src/VTR/UI/PrototypeScene.cs`、`src/VTR/UI/ShellState.cs` |
| 本机设备 | 输入/输出选择、本机电平与SteamVR状态；设备异常可见 | 设备列表与电平已接真数据 | `src/VTR/Services/AudioService.cs`、`src/VTR/MainForm.cs` |
| 空态/禁言 | 无频道空配方正常；被禁言仍能查看/加入/退出/选择 | 禁言状态来自服务器 | `src/VTR/UI/ShellState.cs`、`server/vtr_control.py` |

## UI-03 · VR 工作区

参考：[草图](../UI-Dev/VTR_UI草图_3_VR控制面板.png)。大目标卡、输入区和本机追踪状态优先。

| 功能 | v1.3.1 交互/状态要求 | 当前代码证据与状态 | 代码位置 |
|---|---|---|---|
| 当前发射目标/监听列表 | 唯一目标；无目标不可发；禁言按钮直接显示“被禁言” | 已接真实关系 | `src/VTR/UI/ShellState.cs`、`src/VTR/UI/PrototypeScene.cs` |
| 上一/下一 | 仅在已加入且可发普通频道切换；广播独占禁用；切后需重按 | 已实现（含按住 PTT 不切换） | `src/VTR/MainForm.cs`、`src/VTR/Services/InputMapping.cs` |
| 手动PTT | 鼠标/空格按住发、释放停；依赖焦点的输入失焦清除 | 三源 PTT 已实现 | `src/VTR/Services/PttController.cs`、`src/VTR/MainForm.cs` |
| 后台OpenVR | VRChat前台不打断有效手势；失追/断线即停 | 失焦只清键鼠来源，保留 VR | `src/VTR/Services/SteamVrControl.cs`、`src/VTR/Services/VrInputService.cs` |
| 紧急静音/恢复 | 覆盖全部输入；解除、重连、切台、解除禁言不自动续发 | F12 + 页脚按钮已实现 | `src/VTR/MainForm.cs`、`src/VTR/Services/PttController.cs` |
| 追踪可视化 | HMD/左右手距离、有效性、按键反馈；仅本机数据 | 距离与命中状态已接 | `src/VTR/MainForm.cs`、`src/VTR/UI/PrototypeScene.cs` |

## UI-04 · VR 输入控制

参考：[草图](../UI-Dev/VTR_UI草图_4_VR输入控制.png)。保留预设、映射、实时测试与页面级保存操作方向。

| 功能 | v1.3.1 交互/状态要求 | 当前代码证据与状态 | 代码位置 |
|---|---|---|---|
| 四槽映射 | 无键/扳机/握持/摇杆×无/PTT/上一/下一，可组合（同时按下才命中）；左右手独立开关 | 四功能映射（含临时频道借用）已实现并持久化，摇杆按下为第三输入来源 | `src/VTR/Services/InputMapping.cs`、`src/VTR/UI/LocalPreferences.cs` |
| 距离门控 | 进入/退出迟滞，追踪无效关麦 | 已实现 | `src/VTR/Services/PttController.cs` |
| 手动优先与安全 | 手动优先手势，紧急静音最高；焦点只影响键鼠来源 | 已实现 | `src/VTR/Services/PttController.cs` |
| 切台播报 | 关闭/提示音/简称/全名/提示音+简称；本地简称覆盖，未配时按「去掉频道/广播后缀」推导 | 播报档位与简称已持久化，换台即朗读（SAPI，仅本机扬声器） | `src/VTR/Services/ChannelAnnouncement.cs`、`src/VTR/Services/ChannelFeedback.cs`、`src/VTR/MainForm.cs`、`src/VTR/Config/AppConfig.cs` |
| 实时测试/错误 | 显示本机追踪、距离与当前识别；未装SteamVR/失追解释清楚 | VR 状态与 121 提示已接 | `src/VTR/MainForm.cs`、`src/VTR/Services/SteamVrControl.cs` |

## UI-05 · 频道创建与编辑

参考：[草图](../UI-Dev/VTR_UI草图_5_频道创建与管理.png)。本页仅服务器管理员可达。

| 功能 | v1.3.1 交互/状态要求 | 当前代码证据与状态 | 代码位置 |
|---|---|---|---|
| 新建/修改/删除 | 名称、voice/broadcast类型、public/restricted、描述、标签；voice默认public、broadcast默认restricted | 已实现（含 kind 编辑守卫） | `src/VTR/UI/AdminActions.cs`、`src/VTR/Services/ControlClient.cs`、`server/vtr_control.py` |
| 普通频道绑定 | 多选广播源；广播本身不能绑定其它频道 | 服务端守卫已实现 | `server/vtr_control.py`、`src/VTR/UI/AdminActions.cs` |
| 成员授权 | 只编辑listen/transmit；勾发射自动勾监听 | 授权走 /api/admin/grants | `src/VTR/UI/AdminActions.cs`、`server/vtr_control.py` |
| 保存/撤权结果 | 服务端成功再更新UI；失败原因可见 | 服务端校验拒绝带原因 | `server/vtr_control.py`、`src/VTR/UI/AdminActions.cs` |
| 校验/空态 | 空列表可创建，非法目标/绑定失败不丢原状态 | 编辑弹窗已实现 | `src/VTR/UI/PrototypeScene.cs`、`src/VTR/UI/ShellState.cs` |

## UI-06 · 广播与 BGM

参考：[草图](../UI-Dev/VTR_UI草图_6_广播频道与BGM列表.png)。同一广播容纳多名主动成员，使用共用播放列表。

| 功能 | v1.3.1 交互/状态要求 | 当前代码证据与状态 | 代码位置 |
|---|---|---|---|
| 主动成员列表 | 展示多名真正加入的广播成员及发声状态 | 主动成员与电平已接真数据 | `src/VTR/UI/LiveShell.cs`、`src/VTR/UI/PrototypeScene.cs` |
| 被动收听 | 仅展示来源和播放状态；不提供播放或管理入口 | 绑定收听只读已实现 | `src/VTR/UI/PrototypeScene.cs`、`server/vtr_control.py` |
| 共用播放列表 | 列表/状态只读给合法接收者；playing/paused/stopped 三态 | 三态 + revision 已实现 | `src/VTR/Services/BgmService.cs`、`server/vtr_control.py` |
| 播放/暂停/继续/停止/切曲/循环 | 认证且当前主动进入目标广播的成员可控 | 已实现（成员门禁） | `src/VTR/Services/BgmService.cs`、`server/vtr_control.py` |
| 上传/删除素材 | 仅服务器管理员，在广播外也可操作 | 客户端库与上传已实现 | `src/VTR/MainForm.Bgm.cs`、`src/VTR/Services/BgmService.cs` |
| 并发与回执 | 每广播后提交生效、revision递增；服务端回执为准 | revision 串行提交已实现 | `server/vtr_control.py`、`src/VTR/Services/BgmService.cs` |
| 即时状态 | 服务端可靠Data Packet，HTTP首次/重连/周期校正 | `vtr.bgm.state` 数据包 + HTTP 校正已实现 | `src/VTR/Services/VoiceRoomConnection.cs`、`src/VTR/Services/BgmTiming.cs` |
| 进度/同步 | 按服务端时间定位，偏差>300ms纠正 | 服务器时间对齐已实现 | `src/VTR/Services/BgmTiming.cs`、`src/VTR/Services/BgmPlayer.cs` |
| 独立音量/ducking | 说话只压低对应 BGM | 说话 ducking 已实现 | `src/VTR/Services/BgmDucking.cs`、`src/VTR/MainForm.cs` |
| 缓存/诊断 | 共享200MB上限、LRU；显示占用/手动清理 | LRU + 保护播放文件已实现 | `src/VTR/Services/BgmCache.cs`、`src/VTR/MainForm.Bgm.cs` |

## UI-07 · 服务器成员处置

参考：[草图](../UI-Dev/VTR_UI草图_7_频道成员管理_封禁与踢出.png)。仅服务器管理员；频道可以筛选目标，处罚范围仍为服务器。

| 功能 | v1.3.1 交互/状态要求 | 当前代码证据与状态 | 代码位置 |
|---|---|---|---|
| 成员与记录 | 呼号、在线、参与频道、当前发射目标、全局禁言和封禁记录 | 管理页与快照已接真数据 | `src/VTR/UI/AdminActions.cs`、`src/VTR/UI/LiveShell.cs` |
| 全局禁言/解除 | 全用户所有频道，保留收听与切台；解除后重按才发 | 已实现（同主体跨会话） | `server/vtr_control.py`、`src/VTR/UI/AdminActions.cs` |
| 移出服务器（不封禁） | 确认移除当前会话全部媒体连接，允许再次登录 | 已实现 | `src/VTR/MainForm.cs`、`src/VTR/Services/ControlClient.cs` |
| 封禁24小时 | 确认服务器范围、时长、即刻断连及匿名限制 | 已实现（匿名双指纹尽力） | `server/vtr_control.py`、`src/VTR/Services/ControlClient.cs` |
| 强制移动 | 仅管理员，合法目标、先停发、广播边界 | 已实现 | `src/VTR/Services/ControlClient.cs`、`server/vtr_control.py` |
| 匿名限制 | 明示指纹变化可绕过，缺失仅当前会话移除 | 服务端指纹逻辑已实现 | `server/vtr_control.py` |
| 失败/目标离线 | 不先显示成功；目标消失提示刷新；单目标操作 | 服务端拒绝带原因 | `src/VTR/UI/AdminActions.cs`、`server/vtr_control.py` |

## 共同验收边界

1. 七页仅采用上述有效入口；本期不增加编制字段、远端设备遥测、精确听众计数、频道模板或批量处罚。
2. 普通用户只有listen/transmit业务授权；所有管理操作的最终授权在服务端，不能用UI隐藏代替。
3. 每页覆盖空态、加载中、成功、服务端拒绝、网络失败、权限失效；没有代码证据的控件不标“已实现”。
4. 广播独占失败回滚与主动退出不恢复分开验证；禁言、切台、断线恢复均覆盖按住输入不自动续发。
5. maxTransmitters/忙音、OSC、紧急广播、WebSocket /api/events、缓存预取/30天清理保持延后。60–80人容量按运行风险观测，不设置固定压力测试通过门槛。
6. 具体最小测试引用v1.3.1的T01–T36及STATUS；T19验证listen/transmit而非限时业务授权，T21仅条件诊断；历史草图多余按钮不进入验收清单。

只听普通频道可右键加入；双击反馈“无发射权限”并保留原监听。两频道共享广播的一个引用退出不得断开广播（T17）。本表每页均需覆盖权限撤销及会话失效；暂停/停止、主动成员/被动听众必须分别呈现。
