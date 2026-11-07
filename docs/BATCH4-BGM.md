# 第四批实施：P1-B BGM 协议

规范 §6。**只做这一批：服务端状态机 + 数据消息 + 客户端订阅。**

## 1. 服务端状态

`playback` 表增：`status TEXT NOT NULL DEFAULT 'stopped'`、`revision INTEGER NOT NULL DEFAULT 0`、`duration_ms INTEGER`
（迁移幂等，`PRAGMA table_info` 检测）

状态：`playing | paused | stopped`
- play：`status=playing`，`started_at=提交时刻`，`offset_ms` 默认 0，`revision+1`
- pause：仅 playing 有效；按提交时刻冻结进度到 `offset_ms`，`started_at=NULL`，`revision+1`
- resume：仅 paused 有效；`started_at=提交时刻`，保留 `offset_ms`，`revision+1`
- stop：清 `asset_id/offset_ms`，`loop=false`，`revision+1`；已停止再 stop 幂等不加 revision
- loop 修改：playing 时先折算进度到 offset 再重锚 `started_at`；paused 保持冻结
- 无效命令：409 + 当前快照，不改 revision

每频道串行（进程内锁 + 事务）；`revision` 从库中当前值递增，重启不倒退。

## 2. 控制权

`POST /api/channels/{cid}/playback` 及 pause/resume/stop 必须满足：
- 已认证、目标是 broadcast、`session_channels` 中存在该会话的**主动成员关系**
- 删除 `can_enter_channel` 兜底（有资格但没加入不能控制）
- 管理员在广播外也不能控制；上传/删除音频仍只允许管理员

## 3. 数据消息

提交成功后对该广播 Room 调 `RoomService.SendData`：
- `topic="vtr.bgm.state"`，`reliable=true`，payload 为状态快照 JSON（不含音频、不含 JWT）
- 发送失败不回滚已提交状态；响应里带 `notified:false`，客户端靠 HTTP 校正
- 普通用户 token 设 `canPublishData=false`，服务端忽略客户端发来的同 topic 数据

## 4. HTTP 兜底

`GET /api/channels/{cid}/playback` 返回快照，字段：
`channelId, revision, status, assetId, startedAt, offsetMs, loop, by, serverTime, durationMs`
`serverTime` 为本机 Unix 秒（可小数），供客户端校准时差；读取前先结算到期（非循环自然结束 → stopped + revision+1）。

## 5. 客户端

- `BgmService`：订阅 `RoomVoice.DataReceived`（topic 过滤），按 `revision` 幂等应用；旧/重复 revision 忽略
- 只用服务端 `serverTime` 校准进度，偏差 >300ms 才纠正；不再无条件 2s 轮询主导（轮询降为 30s 校正）
- `BgmForm` 增暂停/继续按钮；按钮态由 `status` 驱动
- PTT 压低只作用于该广播 BGM（按频道归因），普通频道说话不压

## 6. 验收（新增 server/test_bgm_state.py + 客户端编译）

- play/pause/resume/stop 的 revision 单调、状态与字段正确
- 已停止重复 stop 不加 revision；无效命令 409 且快照不变
- 有 listen 资格但未加入广播 → 控制 403；主动成员 → 200
- 广播里第二个成员控制生效并覆盖前者（后提交生效）
- `canPublishData=false` 在签发的 token 中可见
- 发送失败路径：monkeypatch SendData 抛错 → 状态已提交且 `notified:false`
- 现有八套测试继续全 PASS；客户端 `dotnet publish` 0 error

## 7. 交付

一次提交，英文 message；只打 49061；不碰生产；SDK 可靠包接收签名无法验证的写“待验证”。
