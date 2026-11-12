# 第八批 B：管理页接真数据（角色 / 频道 / 成员 / VR 映射）

在 8A 之上补管理面，界面布局不变。

## 1 权限管理页

- 左栏角色 = `ControlClient.RolesAsync()`（`GET /api/roles`），带 `[管理]` 标记（`is_admin`）
- 选中角色 → 中栏填名字/描述/`管理权限`/可进入频道复选（来自 `/api/channels` 的真实频道）
- `[保存]` → `SaveRoleAsync(id, body)`；新建 → `SaveRoleAsync(null, body)`
- `[删除角色]` → `DeleteRoleAsync(id)`；服务端 409（最后一个管理角色）原样提示
- 右栏成员 = `role.members` 对应呼号；`[移除]` → `RevokeRoleAsync`

## 2 成员列表授予身份

- 右键 `授予身份 ▸` 列出全部角色，已有打勾
- 勾选/取消 → `GrantRoleAsync` / `RevokeRoleAsync`，成功后刷新成员与角色页
- 批量（Shift/Ctrl 多选）一次提交同一组 user_ids

## 3 频道管理

- 频道列表来自 `/api/channels`；`[新建频道]`、`[编辑]`、`[删除]`
- 编辑对话框：名称、类型（voice/broadcast）、描述、软上限、`可进入的角色` 复选框
- 保存 → `SaveChannelAsync(..., role_ids)`；全不勾 = 公开（服务端已支持）
- 删除 → `DELETE /api/admin/channels/{id}`，二次确认；成功后刷新列表

## 4 VR 映射持久化

- 四功能表 + 临时频道列表存进 `vtr.cfg`（`InputMapping` 现有结构，扩展到四功能）
- 每项：`func`、`hand`（left/right，必选）、`trigger`、`grip`
- 保存即写配置并重建 `InputMapping`；`未选择手柄` 的行不写盘并提示

## 5 设置页

- 输出/输入设备、BGM 缓存上限、自动连接：存 `vtr.cfg`
- 只做已有字段，不新增设置项

## 6 验收

- 管理员登录后：建角色 → 改名字 → 勾频道 → 保存 → 刷新后仍在
- 删最后一个管理角色被拒并显示原因
- 建频道勾一个角色 → 匿名账号在左栏看到灰行、点不进；管理员可进
- 删除「指挥」频道成功，列表刷新
- 授予身份后，被授予者重连即可进对应频道
- `--render demo` 18 张保持不变；publish 0 error
