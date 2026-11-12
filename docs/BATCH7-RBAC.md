# 第七批：服务端 RBAC（角色 = 名字 + is_admin）

依据 `docs/DESIGN-DELTA-v1.3.2.md`。只改服务端，不动客户端，不重启生产实例。

## 数据模型

新增三张表（沿用现有 `CREATE TABLE IF NOT EXISTS` 迁移风格）：

```sql
roles(id TEXT PRIMARY KEY, name TEXT NOT NULL UNIQUE, description TEXT DEFAULT '',
      is_admin INTEGER NOT NULL DEFAULT 0, created_at REAL NOT NULL);
role_members(role_id TEXT NOT NULL, user_id TEXT NOT NULL, PRIMARY KEY(role_id,user_id));
channel_roles(channel_id TEXT NOT NULL, role_id TEXT NOT NULL, PRIMARY KEY(channel_id,role_id));
```

迁移（幂等，启动时执行一次）：

1. 若 `roles` 为空：插入一个 `is_admin=1` 的角色，名字取 `settings` 里的 `admin_role_name`，缺省 `管理员`；
   把所有 `users.is_admin=1` 的用户写进 `role_members`
2. `users.is_admin` 保留但**不再作为判定依据**（仅用于迁移兼容）；管理员判定改为"拥有任一 is_admin=1 的角色"
3. `channel_perms` 表保留不动，但不再参与任何判定（回滚用）

## 权限判定（替换现有实现）

```python
def user_roles(c, uid) -> set[str]
def is_admin_user(c, uid) -> bool          # 任一角色 is_admin=1
def can_enter_channel(c, s, ch) -> bool:
    roles = set of role_id for channel in channel_roles
    if not roles: return True              # 无限制 = 所有人（含无角色、匿名）
    return user_roles(c, s.user_id) & roles != empty
def can_transmit(...)                       # can_enter AND kind=='voice'
def can_receive_broadcast(...)              # 保持现状：只看 bindings，不看角色
```

匿名会话（`users` 表里没有对应行）视为无角色用户，只受"无限制频道"约束。

## 接口

管理端（需 `is_admin_user`）：

```
GET    /api/roles                      → [{id,name,description,is_admin,members:[uid...],channels:[cid...]}]
POST   /api/roles                      {name,description?,is_admin?}
POST   /api/roles/{id}                 {name?,description?,is_admin?,channels?[]}
DELETE /api/roles/{id}                 → 若这是最后一个 is_admin=1 的角色，返回 409 与原因
POST   /api/roles/{id}/members         {user_ids:[...]}   → 批量授予
DELETE /api/roles/{id}/members         {user_ids:[...]}   → 批量移除
```

频道角色（并入现有保存接口）：`POST /api/admin/channels` 与 `POST /api/admin/channels/{id}`
的 body 增加 `role_ids: [...]`；空数组 = 不限角色。响应里回显 `roleIds`。

会话端：

- `POST /api/session/join` 的 `user` 对象增加 `roles: [{id,name,is_admin}]`
- 新增 `GET /api/session/roles?sid=` 返回自己的角色（前端刷新用）
- `/api/session/channels` 每项增加 `canEnter: bool`、`canTransmit: bool`，前端据此置灰

废弃：`POST /api/admin/grant`（返回 410 与说明），`/api/admin/channels/{id}` 里的 `perms` 字段忽略。

## 管理入口

`/api/admin/*` 全部改为 `is_admin_user` 判定；`admin_sessions` 与口令登录流程保持现状不删，
但登录成功后按用户角色判定权限（无管理角色则 403）。

## init-admin

```
python3 vtr_control.py init-admin <username> [--role-name NAME] [--token]
```

- 建用户、建角色（`is_admin=1`，名字取 `--role-name`，缺省 `管理员`）、写入 `role_members`
- 仅当 `roles` 表为空时可用；已有管理员角色则拒绝，退出码 1
- `--token` 模式仍不提示密码

## 测试

- 更新受影响用例：`test_admin.py`、`test_control.py`、`test_multichannel.py`、`test_exclusive_mute.py`、
  `test_anon_boundary.py`、`test_relations.py`、`test_bgm.py`、`test_bgm_state.py` 里所有依赖 grant 的地方
- 新增 `test_roles.py` 至少覆盖：
  1. 无限制频道：无角色用户可进
  2. 受限频道：无角色 403，有该角色可进
  3. 多角色并集：两个角色各允许一个频道，用户两者都有则两个都能进
  4. 删除最后一个管理角色 → 409
  5. 授予/移除角色后，受限频道准入立即变化（不需要重连）
  6. 匿名用户只能进无限制频道
  7. 广播绑定音频不受角色影响（无广播角色也能收听到绑定音频）
- 全部测试在 **49061 测试实例** 上跑，禁止打生产库

## 验收

- 九套旧测试 + `test_roles.py` 全绿
- `GET /api/server/info` 不变
- 服务端代码里搜索 `channel_perms` 只剩迁移与回滚用途
