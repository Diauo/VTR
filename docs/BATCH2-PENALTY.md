# 第二批实施：P0-B 权限与处罚闭环

规范 §2、§5、§6.3。**只做这一批。**

## 1. 签发前复核（服务端）

每次签 LiveKit token 前重查，任一不过即拒绝或降权：
- 会话存在且未过期（`get_session` 已有，补 expires 语义一致）
- 目标频道仍在 `session_channels` 里（不得凭旧配方签发）
- 该频道 `listen/transmit` 仍有效（含 public 默认与显式覆盖）
- 用户 `active=1`，未被全局禁言、未在封禁期
- 绑定广播：绑定关系仍在，且未解除

## 2. 处罚作用于全部会话

- `admin_mute` / `admin_kick` / `admin_ban`：按 `user_id`（匿名按设备指纹）找出**该主体所有 sid**，逐个处理，不只是请求里那个
- 禁言：立即 `lk_remove` 发布权限 / 停发；token 重签时 `canPublish=false`
- 踢出：移除所有 Room、删会话、写封禁（按现有口径）
- 解除禁言：重建音轨但**保持 PTT OFF**，需用户重新触发；不得自动开麦

## 3. 匿名指纹降级

- `join` 时带 `device`/`hwid` 则计算指纹；缺任一分量 → `deviceBound=false`，封禁降级为会话级
- 文档与响应都要明确这个限制，不假装严格

## 4. 会话失效路径

- 用户 `active=0`、凭据撤销、认证方式关闭（`allow_token/account` 关闭）→ 相关会话全部失效，后续请求 401

## 5. 验收

新增 `server/test_penalty.py`：
- 同一用户两个会话，禁言后两处都发不了
- 禁言中的用户切频道仍可听、可加入，但 token `canPublish=false`
- 解除禁言后 token 恢复 `canPublish=true`，但客户端不得自动开麦（服务端只保证权限，客户端断言放第三批）
- 踢出后该用户全部会话失效，重连被拒（封禁期内）
- 匿名带完整指纹被封 → 再次登录被拒；仅带 `device` → `deviceBound=false` 且不被封
- 用户 `active=0` / 关闭 `allow_account` → 既有会话 401

## 6. 交付

- 一次提交，英文 message
- 现有六套测试必须继续全 PASS
- 只打 49061；不碰生产
- 不新增依赖；不改客户端 UI（客户端断言留给后续批次）
