# 第七批 B：管理员直通 + 频道不再隐藏

指挥官 2026-11-12 定稿两点，覆盖上一条实现。

## 1 管理员可进所有频道

```python
def can_enter_channel(c, s, ch) -> bool:
    if is_admin_user(c, s.user_id):
        return True          # 管理员直通，含广播频道
    roles = channel_roles(ch)
    if not roles:
        return True
    return bool(user_roles(c, s.user_id) & roles)
```

- 管理员对**任何**频道可进，包括 `kind='broadcast'`
- 管理员进广播频道时，独占与互斥语义不变（进去照样清空其它关系）
- `can_transmit` 仍受频道类型限制：广播频道不可发射，管理员也一样

## 2 无权限的频道不隐藏，只禁止入内

现状：`/api/session/channels` 会把无权限频道过滤掉，玩家看不见。改为：

- **返回全部频道**，每个频道带 `canEnter: bool`、`canTransmit: bool`
- 无权限时 `canEnter=false`，频道照常出现在列表里
- `POST /api/session/select-channel` 与 `join-channel` 对无权限频道仍返回 **403**，
  detail 固定为 `无权进入该频道`

客户端据此把该行画成不可进入（禁止光标 + 灰字），而不是从列表里消失。

## 3 测试

更新 `test_roles.py` 与 `test_anon_boundary.py`：

- 断言频道**仍在列表里**且 `canEnter=false`（原来断言"看不到"的用例改掉）
- 断言无权限用户 `select-channel` 返回 403 且 reason 为 `无权进入该频道`
- 新增：管理员可进受限频道；管理员可进受限的广播频道；管理员进广播后独占语义正常
- 其余套件全部回归

跑在 49061 测试实例，不碰生产库。

## 验收

- 249 → 更多项测试全绿
- 匿名用户频道列表长度与管理员一致（只是 canEnter 不同）
