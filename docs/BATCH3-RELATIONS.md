# 第三批实施：P1-A 频道关系与配方

规范 §3、§4。**只做这一批，服务端为主。**

## 1. select-channel 事务化

- 顺序：校验（会话/目标存在/进入资格/发射资格）→ 提交成员关系 → 清理旧关系与媒体 → 回写配方
- 任一步失败：回滚到操作前状态（成员集合、`tx_channel_id`、已提交的 Room 移除），并返回 409 + 当前快照
- `clear_other_channels` 的 `lk_remove` 失败不能静默：记录并重试一次；仍失败则本次操作失败并回滚，不再“假成功”
- 广播独占时点普通频道 = 主动退出广播再进入（不报错），旧普通频道集合不恢复

## 2. 配方版本稳定

- `version` 改为稳定递增：仅当配置/成员关系/权限/绑定真变化时 +1，不再用毫秒时间戳
- 同一状态下重复请求返回同一 version
- 客户端可据此判定是否需要刷新

## 3. 广播引用计数

- 两个 voice 频道绑同一 broadcast：任一方仍在收听则广播 Room 保持
- 最后一个引用退出才 `lk_remove` 并断开
- 引用变化要更新相关会话的配方（`bindings` 变化），并触发 version +1

## 4. 非法组合拒绝

- `listen=false, transmit=true`：400，不落库，返回原记录
- 已有非法数据：迁移时清 `transmit`，保留 `listen`
- `transmit=true` 必须 `listen=true` 的服务端校验覆盖 `grant`、`join`、`select`、`build_recipe` 所有入口

## 5. 验收（新增 server/test_relations.py）

- 失败回滚：构造 `lk_remove` 失败（monkeypatch）→ 操作返回失败且状态未变
- 版本稳定：同状态连续取配方 version 不变；加频道后 +1
- 引用计数：两频道绑同一广播，一个退出后广播仍可用；第二个退出才断开
- 非法组合：`grant` 传 `listen=false,transmit=true` → 400；`select` 对无 transmit 频道 → 拒绝且不改成员关系
- 广播中双击普通频道 → 自动切换、无 403、旧集合不恢复

## 6. 交付

- 一次提交，英文 message；现有七套测试全 PASS（新增第八套）
- 只打 49061，不碰生产
- 不改客户端交互（第四批/UI 批次处理）
