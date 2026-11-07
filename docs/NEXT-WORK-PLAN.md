# VTR 下一步工作计划（代码对齐 v1.3.1）

基线：`46a6f75` 源码 / 文档 `2ad0620`。规范：`docs/design/VTR-Design-v1.3.1.md`。
原则：先服务端后客户端，先权限后体验；每批一个可回滚提交，跑对应 T 用例。

## 第一批 P0-A 统一管理员身份

改动点
1. `server/vtr_control.py` SCHEMA 增 `users.is_admin`，迁移：存量管理员账号标记；首个管理员由本机 CLI 初始化（`--init-admin <username>`），不写死口令
2. `join` 响应返回 `isAdmin`、`authModes`（三开关）、`serverName`（对应 `/api/server/info` 一并做）
3. 所有管理路由改为 `require_admin`：去掉 `admin_kick` 的 `member.kick` 旁路、`mute`/`move` 的 `manage` 旁路、audio 管理门禁统一
4. 旧 `admin_sessions` / `x-vtr-admin` / WebUI localStorage 兼容：保留读取作为过渡，新登录一律签发用户会话；旧口令仅 `--init-admin` 应急用
5. 客户端 `ControlClient` 去掉 `AdminLoginAsync` 流程，`ConnectDialog` 不再要管理凭证

验收：T01–T03、T24、T34、T36；R01、R02
风险：存量部署迁移后无人可管 → 初始化命令必须幂等且有明确提示

## 第二批 P0-B 权限与处罚闭环

1. 每次签发 token 前复核：会话有效、频道 listen/transmit、绑定、封禁、禁言
2. 禁言/踢出对**该用户全部会话**生效（不是只改目标 sid）；解除禁言后重发布音轨但保持 PTT OFF
3. 匿名双指纹缺失时降级为会话级，并在 join 返回 `deviceBound=false`
4. 撤销/禁用/关闭认证方式时使对应会话失效

验收：T08–T10、T27、T30、T34；R07、R09
待验证：旧 JWT 残留窗口、连接期间续签（需实机）

## 第三批 P1-A 频道关系与配方

1. `select-channel` 先校验后提交；`clear_other_channels` 的 `lk_remove` 失败要补偿并回滚
2. 配方 `version` 改为稳定版本号（配置/会话真变化才递增），不再用毫秒时间戳
3. 广播引用计数：两个频道绑同一广播，最后一个引用退出才断开
4. `listen=false, transmit=true` 非法组合拒绝；客户端勾选联动

验收：T04/T05、T17–T20、T26、T28、T31；R06

## 第四批 P1-B BGM 协议

1. 服务端 `playback` 表增 `status`(playing/paused/stopped)、`revision`、`duration_ms`；写入串行、revision 递增
2. `POST /playback` 校验**主动广播成员**（`session_channels`），不再是 `can_enter_channel`
3. 提交后通过 LiveKit `RoomService.SendData`（topic `vtr.bgm.state`，reliable）广播；消息不含音频与 JWT
4. 客户端 `RoomVoice` 订阅 `DataReceived`，`BgmService` 按 revision 幂等应用，HTTP 轮询降级为校正
5. 暂停冻结进度、继续从 offset 恢复、停止清空 asset

验收：T22/T23、T29、T32、T35；R03、R04、R08
待验证：SDK 0.1.4 的可靠包接收签名与服务端来源校验

## 第五批 P1-C 输入安全

1. `OnDeactivate` 只停键鼠 PTT，不停 OpenVR 手势
2. 新增 SAFE_OFF 释放重按锁：失追、断线、失权、切台、紧急静音、解除禁言后必须重新触发
3. 切台期间禁止发射；发射中切台先停发

验收：T05/T11/T12、T27；R05
说明：实机（VRChat 前台 + SteamVR）只能由指挥官执行

## 第六批 P2 体验与资源

1. Ducking 按广播归因：只压该广播的 BGM，普通频道说话不压全部音乐
2. 缓存：正在播放必保护、其余 LRU、下载后哈希校验、超限提示原因
3. UI 逐页补齐（按 `FEATURE-MATRIX`），只对管理员显示管理入口；广播新建默认 restricted
4. 记录正常通信内存（目标 ≤100 MB）与 7z 体积（期望 ≤50 MB），同环境同构建

验收：T06/T13/T14/T15、T25、T33、T36

## 依赖关系

```
P0-A 身份 ──> P0-B 处罚 ──> P1-A 配方 ──> P1-B BGM
                                  └──> P2 UI
P1-C 输入（独立，可并行）
```

## 执行纪律

- 每批：改前备份、隔离测试库 49061、跑现有五套测试 + 对应 T 用例、单次提交
- 现有测试里有断言旧权限的（如 `member.kick` 可踢人），必须随规范更新，不允许为了过测试保留旁路
- 服务端改动不重启生产 49060，除非指挥官批准
- 任何"待验证"项不得写成"已通过"
