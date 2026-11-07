> 历史资料，已失效，仅用于回溯；实施遵循 [v1.3.1](../../../design/VTR-Design-v1.3.1.md)。

# 任务：VTR 设计审计销项 + v1.3 定稿（只写文档，不改代码）

## 依据（按优先级）

1. `docs/archive/history/docs/VTR-v1.2.1-Design-Audit-and-Hermes-Revision.md` —— 本轮唯一权威，A01–A16 与七条不可变原则以它为准
2. `docs/archive/history/docs/design/VTR-Design-v1.2.1.md` —— 现行基线
3. `docs/FEATURE-MATRIX.md`、`docs/archive/history/docs/DESIGN-DIFF.md`
4. `server/vtr_control.py` 最新代码 —— 一切“已实现”结论必须以代码为准

## 交付三份

1. `docs/archive/history/docs/design/VTR-Design-v1.3.md` —— 干净的统一设计正文，不保留“旧方案错→新方案修”的历史叙述
2. `docs/archive/history/docs/DESIGN-AUDIT-RESOLUTION.md` —— A01–A16 逐条销项：当前代码事实（带 file:line）→ 与设计差异 → 修订规则 → 是否需改代码 → 最小测试 → 状态（已实现/待实现/延后）
3. 更新 `docs/FEATURE-MATRIX.md` —— 去掉频道管理员、禁言当前频道、移出单频道、角色字段、收听人数等已被否决的入口与说法

另在交付末尾附「最小代码修改清单 + 依赖顺序」。

## 必须核查的代码点（逐项给 file:line 证据）

- 管理员判定：`is_admin` / `require_admin`，以及每个管理接口是否还有第二条放行路径（已知 `admin_kick` 允许持有 `member.kick` 的普通会话）
- `permissions_for` 的 listen/transmit/manage 语义，匿名边界
- 全局禁言：`person_mutes` 的粒度与 token 签发处 `canPublish`
- 广播成员身份：`join-channel` / `select-channel` 的独占与回滚
- BGM：`playback_set` 的权限条件（是否只查 listen）、`GET /audio`、缓存
- LiveKit token：TTL、撤权后旧 JWT 的实际效力
- PTT 失焦：客户端是否存在“窗口失焦即关麦”的逻辑
- 客户端 DataReceived：`RoomVoice` / `LiveKitVoiceService` 是否已订阅数据消息（决定 BGM 数据消息是“已实现”还是“待实现”）

## 硬性要求

- 结论必须带 `文件:行号`；没核到的写“待验证”，不许猜
- 不新增 RBAC、频道管理员、审批流、独立消息服务
- 不修改任何源码，不跑重构
- 中文，v1.3 控制在 700 行以内，销项文档一表到底
