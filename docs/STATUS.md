# VTR 实施现状与开发交接

日期：2026-11-07。遵循唯一规范 [设计 v1.3.1](design/VTR-Design-v1.3.1.md)，入口为[根 README](../README.md)。代码基线：`46a6f75c0d32021ea02fde31230c6e3e00aa7127`，本轮仅更新服务端文件头规范注释，未改业务逻辑；源码行号以此快照为准。未连接生产服务、未运行业务测试、Windows客户端、SteamVR或现场部署验证。

| 类别 | 本轮可作出的结论 |
|---|---|
| 已实现且验证 | 本轮只完成文档/源码静态核对与链接检查；没有新增功能运行验收。历史报告中的12 Room、3 Room 66MB、7z 41MB及19/14项测试为旧记录，不等同于当前基线通过 |
| 代码存在但待验证 | 三登录分支、多Room配方、广播独占、全局禁言记录、频道CRUD、DPAPI、输入映射/距离门控、BGM下载/播放/轮询/LRU基础；下面逐项指出尚未闭环部分 |
| 未实现 | 同一普通身份管理员、全部门禁清理、三认证开关完整执行、播放paused/revision/可靠通知、跨会话撤权及安全恢复等，见下表 |
| 明确延后 | maxTransmitters/忙音、OSC、紧急广播、额外WebSocket、复杂音频路由、缓存预取/30天清理、模板/批量处罚/远端遥测；不设固定60–80人压测门槛 |

## 入口与最小修改顺序

| 顺序/覆盖 | 当前源码事实与入口 | 后续必须完成与最小验证 |
|---|---|---|
| P0 身份/管理；A01/A12 | server/vtr_control.py：SCHEMA无isAdmin；join只有匿名启停；is_admin查独立admin_sessions；admin_login口令发8h会话；ADMIN_HTML用localStorage及x-vtr-admin。src/VTR/Services/ControlClient.cs的AdminLoginAsync与ConnectDialog仍有管理凭证流程 | 设计§2.1完整迁移：单一用户标记/首管理员本机初始化/正常登录返回isAdmin/安全Cookie适配/旧会话失效；清kick的member.kick、mute/move的manage旁路与audio管理门禁。三开关和server/info；T01–03/T24/T34/T36覆盖所有管理路由及失效会话，不只测隐藏按钮 |
| P0 资格与处罚；A05/A07/A15 | get_session只查会话和闲置期限；build_recipe已有成员未重验listen；admin_grant只写库；person_mutes全局存储，但即时更新仅目标sid；匿名双指纹缺失退化不保证新登录封禁 | 每次签发复核身份/授权/绑定/封禁；全部主体会话撤权/禁言，解除后必要重发布但保持OFF。Token撤销/禁用/关闭方式使相应会话失效；匿名限制如实提示。T08–10/T27/T30/T34；旧JWT重放、到期前重连、连接期间SDK续签均为实际部署待验证，不能承诺永久即时撤销 |
| P1 关系/配方；A06/A09/A13 | select/join先验证但clear_other_channels忽略lk_remove结果；RoomVoice.Connect在提交后；build_recipe每次用毫秒时间戳version；ControlClient.Recipe.Rooms已有DistinctBy(ChannelId)，members来自LiveKit在线名单 | 事务与外部媒体补偿、稳定配方版本、JWT续签独立；源ID引用计数；主动成员由session_channels推导；listen/transmit非法写入拒绝及UI联动。T04/05/17–20/26/28/31，注入数据库/移媒体/目标连接失败；只听双击不清原监听 |
| P1 输入；A03/A07 | MainForm.OnDeactivate全局ForceOff，UpdateInputs随后仍运行；Services/InputMapping.cs已有四槽、左右开关及90ms消歧；PttController已有距离/手动优先 | 区分键鼠焦点与后台VR；补SAFE_OFF释放重按锁；切台、失追、断线、失权、解除禁言及紧急静音后不续发。T05/11/12/27；两手与VRChat前台实机验证 |
| P1 BGM；A02/A08/A09/A10 | playback_set仅查can_enter_channel而非is_member；playback无status/revision，只有asset_id/started_at/offset_ms/loop/by/updated_at；客户端BgmService只有播放停止及约2秒HTTP轮询，RoomVoice无DataReceived | 先成员门禁、持久三态/revision及串行提交，再完整回执、可靠SendData/来源验证/HTTP补偿；防旧下载/回调覆盖。补durationMs、暂停/继续及结束结算。ControlClient/BgmService/BgmForm和服务端同步协议；T22/23/29/32/35，多成员并发、暂停晚加入、断线恢复及通知丢失 |
| P2 混音/缓存；A11/A14 | MainForm以任意远端或本地PTT压低全部音乐；BgmService.TrimCache保护全部Assets，跨实例正在播放保护不足，下载后哈希校验待补 | 按广播归因duck、共享播放保护/LRU、大小和哈希验证、占用/超限原因；T15/25。配方源ID去重必须完成；跨Room人级去重只在真实复现时按T21修复 |
| P2 UI/资源；A04/A13/A16 | MainForm.Workspaces、ConnectDialog、InputDialog、ChannelEditorDialog、BgmForm、MembersDialog提供页面基础，完整绘制/权限/异常态待验证；softLimit在线是活动关系计数；max_transmitters字段未在签发时限制人数 | 按矩阵逐页补齐及只显示管理员入口；广播默认restricted、public风险提示；软容量只提示。T06/13/14/33/36；正常通信进程内存争取≤100MB，空载B/Room增量为诊断；同环境记录win-x64自包含7z（期望≤50MB）和ZIP；部署按participant及ICE模式核对端口，不按Room推算 |

完整A01–A16历史逐接口审计保存在[归档销项记录](archive/history/docs/DESIGN-AUDIT-RESOLUTION.md)，接手开发无需读取该档案：上述表及现行设计已包含未完结约束。旧部署、体积与测试记录原文见[原STATUS](archive/history/docs/STATUS-2026-11-05.md)及[PoC报告](archive/history/docs/POC-REPORT.md)，不能外推为当前版本通过。

## 审计与回归编号最小定义

A 为审计问题，R 为回归场景；下表定义编号含义，不表示实现或测试已通过。现行验收细节以设计 T01–T36 为准。

| 编号 | 一句话含义 |
|---|---|
| A01 | 所有管理 API 统一管理员门禁，清除普通会话及旧权限旁路。 |
| A02 | BGM 控制要求当前主动广播成员，进入资格或绑定收听不足以控制。 |
| A03 | 窗口失焦只清键鼠 PTT，保留后台 OpenVR 并落实安全重按锁。 |
| A04 | LiveKit 端口按 participant 与实际 ICE/Mux 模式规划，不按 Room 数推算。 |
| A05 | 撤权及处罚覆盖全部相关会话，每次签发复核资格并记录旧 JWT 限制。 |
| A06 | 频道切换先校验后提交，数据库与外部媒体失败均须恢复或明确降级。 |
| A07 | 全局禁言即时覆盖同主体会话，解除后必要时重发布且保持 PTT OFF。 |
| A08 | BGM 增加可靠数据通知、来源验证与 HTTP 补偿。 |
| A09 | 配方版本与每频道播放 revision 稳定持久，JWT 续签独立。 |
| A10 | BGM 命令串行提交完整快照，旧下载与播放器回调不得覆盖新状态。 |
| A11 | Ducking 按广播归因，只压低对应广播的 BGM。 |
| A12 | 三认证方式独立启停，公开能力查询与登录 UI 同步。 |
| A13 | UI 管理入口、处罚范围和主动/被动成员展示遵循统一身份规范。 |
| A14 | 共享缓存保护正在播放文件，其余按 LRU 淘汰并如实显示超限。 |
| A15 | 匿名双分量指纹尽力防重复，缺失或变化可绕过须明确提示。 |
| A16 | 发射人数限制等功能延后，保留软容量提示且不设固定人数压测门槛。 |
| R01 | 普通成员不能调用任何管理 API，通信仍按频道授权。 |
| R02 | 管理员可全局禁言，保留历史 manage 的普通成员仍不得禁言。 |
| R03 | 绑定听众及有资格未进入者不能切曲，主动认证广播成员可控。 |
| R04 | 三名广播成员并发发声与切曲后状态一致，音频按有效绑定分发。 |
| R05 | VRChat 前台时后台 OpenVR PTT 连续可用，键鼠按住失焦即停。 |
| R06 | 无权目标、提交或媒体失败不得静默丢失旧关系，正常退出不恢复旧集合。 |
| R07 | 全局禁言即时停发，解除后可重建轨道但保持 OFF 并要求重按。 |
| R08 | 缓存命中快速应用新 revision，旧/重复通知不回退，重连由 HTTP 校正。 |
| R09 | 移出/封禁立即处理媒体并拒绝非法新签发，记录旧 JWT 残留及 TTL 边界。 |
| R10 | 空配方正常、听发分离、禁言可切台，匿名可发 public voice 但不可主动进广播。 |

## 最小实施验收

按表顺序先P0统一身份与处罚，再关系/输入、BGM协议和UI。每批执行设计对应T用例并保存代码提交、环境、命令及结果，失败和无法验证项明确标注。已有测试入口为server/test_control.py、test_anon_boundary.py、test_multichannel.py、test_exclusive_mute.py、test_bgm.py；旧脚本可能断言旧权限，须按新规范调整后在隔离测试库运行，不能直接打生产。

部署/SDK待验证：LiveKit实际版本、ICE范围或Mux、防火墙及NAT；旧JWT撤销/过期/重放和连接期间续签；SDK0.1.4可靠包接收签名/服务端来源/canPublishData；撤轨后解除禁言的重新发布；Windows后台VR、正常通信资源、缓存命中同步及无缓存缓冲。没有实际数据不得标“通过”。

## 零上下文检查

| 问题 | 现行定位 |
|---|---|
| 组件、启动、部署 | README、server/README；设计§1/9/11 |
| 三登录、管理员及初始化 | 设计§2/2.1；本表P0 |
| 频道创建、授权、配方 | 设计§2–4/11；矩阵UI-02/05 |
| 双击/右键/VR/独占与失败 | 设计§3/7；T05/19/26/28 |
| 多人广播、暂停继续及听众 | 设计§3/6；矩阵UI-06 |
| revision、可靠包、HTTP、duck/cache | 设计§6；本表BGM及缓存 |
| 输入映射与SAFE_OFF | 设计§7；矩阵UI-03/04 |
| 能力现状与下一步 | 本文四类状态及优先级表；实际通过仍需记录 |

## 本轮文档收口核对

| 定点修订 | 现行落点 |
|---|---|
| B1 | 设计§2.1：同一身份、首管理员初始化、旧admin/login/头/Cookie适配及失效边界；不是已实现声明 |
| B2 | 设计§6：三态、进度公式、各命令/自然结束/循环和revision；矩阵UI-06；T35 |
| B3 | 设计§3、UI-05、T36：广播restricted默认及public风险提示，voice仍public |
| B4 | 设计§2/3、UI-05、T19：拒绝非法授权、UI联动、public显式覆盖和只听交互 |
| B5 | T19改为授权约束验收；无临时业务授权入口/字段/API，短期JWT与封禁保留 |
| B6 | 设计§9及本表资源行：进程约100MB优化目标、空载/Room诊断、自包含7z期望≤50MB |
| B7 | T17引用计数、T21条件诊断、旧JWT/连接续签部署待验证 |

归档清单及原用途见[历史索引](archive/README.md)。设计基线/评审、GUI重建设计、旧Prompt、PoC/性能和旧实施计划均保留；七张草图与诊断脚本/原始证据未移动。`docs/tactical-dark-source.patch` 是旧UI实施证据，不能应用为现行设计。服务端模块头部已更新为现行设计路径与主动广播成员播放门禁说明；业务逻辑未改。

验证仅检查仓库 Markdown 文件目标、当前文档术语及文档/注释变更范围；不验证外部网址或部署可用性。
