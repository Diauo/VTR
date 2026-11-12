# 第七批 C：修接口语义（session/channels vs channels）+ 管理员角色回填

第七批 B 把 `/api/session/channels` 改成了"返回全部频道"，破坏了它原本的语义（我的成员关系），
导致 `test_multichannel` / `test_exclusive_mute` 的「初始无已加入频道」失败。按下面拆开。

## 1 两个接口分工

```
GET /api/channels          → 全部频道（含无权限的），每项带 canEnter / canTransmit / kind / 人数
GET /api/session/channels  → 只返回我加入的频道（session_channels 里的行）+ txChannelId / muted
```

- `session/channels` 恢复原语义：**只含成员关系**，不掺未加入的频道
- 受限频道的可见性只在 `/api/channels` 体现
- 两者都带 `canTransmit`（session/channels 里对已加入频道给真实值即可）

## 2 管理员角色回填

`is_admin_user()` 只认角色（`role.is_admin=1`），但通过
`POST /api/admin/users` 建成 `is_admin=1` 的用户没有角色 → 判不出管理员，
新增的「管理员可进受限频道」用例因此 403。

修：

- 任何把 `users.is_admin` 写成 1 的路径（建用户、改用户），若该用户不在任一 `is_admin` 角色里，
  自动把他加进第一个 `is_admin` 角色；不存在这样的角色时建一个（名字取 `settings.admin_role_name`，缺省 `管理员`）
- 同样处理 `users.is_admin=0` → 从所有 `is_admin` 角色里移除（避免"降权了却还是管理员"）
- 迁移里已有的回填逻辑保持不变

## 3 测试

- `test_anon_boundary.py`：把「保留受限频道并标记不可进入」的断言移到 `/api/channels`；
  `session/channels` 只断言成员关系
- `test_multichannel.py` / `test_exclusive_mute.py`：恢复「初始无已加入频道」的原断言（应自动变绿）
- `test_roles.py`：管理员直通用例保持在 `/api/session/select-channel` 上，确认 200
- 其余套件回归

## 验收

- 十套全绿（预期 253 项）
- 匿名 `/api/channels` 与管理员返回相同数量频道，仅 canEnter 不同
- 匿名 `/api/session/channels` 在未加入任何频道时为空
