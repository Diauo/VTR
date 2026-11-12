# 第八批：客户端接真数据（界面不动）

前提：服务端 RBAC 已上线（角色、频道角色、管理员直通、频道不隐藏）。
目标：把原型的假数据源换成真服务，**界面布局与视觉一行不改**。

## 边界

- 保留：`UI/Scene.cs` 原语、`MainForm` 区域布局、五个主视图 + 权限管理页、模态
- 替换：`UI/PrototypeState.cs`（假数据）→ 真状态容器
- 不重写 `Services/`，只补缺的方法

## 一、ControlClient 补齐

```csharp
Task<List<RoleInfo>> RolesAsync();                       // GET /api/roles
Task<bool> SaveRoleAsync(string? id, object body);        // POST /api/roles, /api/roles/{id}
Task<bool> DeleteRoleAsync(string id);                    // DELETE /api/roles/{id}
Task<bool> GrantRoleAsync(string roleId, string[] userIds);
Task<bool> RevokeRoleAsync(string roleId, string[] userIds);
Task<SessionState> SessionChannelsAsync();                // 已有，补 canEnter/canTransmit 解析
```

`SaveChannelAsync` 的 body 增加 `role_ids`。
`JoinResult` / `SessionState` 增加 `Roles`、`IsAdmin`。

## 二、状态容器

```csharp
class AppState {
  JoinResult? Session;           // sid, identity, roles, isAdmin
  List<ChannelRow> Channels;     // 含 Kind/CanEnter/CanTransmit/绑定/人数
  List<MemberRow> Members;       // 呼号/角色/频道/状态/是否发声
  List<RoleRow> Roles;           // 权限管理页
  string? TxChannelId;           // 唯一发射目标
  List<string> Listening;        // 已加入收听
  string StatusLine;             // 底栏
  bool Emergency;
}
```

数据来源：

- `Session` ← `JoinAnonAsync` / `JoinTokenAsync` / `JoinAccountAsync`
- `Channels` ← `SessionChannelsAsync()` 每 500ms
- `Members` ← `MembersAsync()` 每 1000ms（仅大厅/成员可见时）
- `Roles` ← `RolesAsync()` 管理员登录后拉一次，改动后重拉
- BGM ← `BgmService` 事件（本来就推）
- PTT/紧急静音 ← `PttController`

## 三、把每个控件接上（不许留空）

| 控件 | 调用 |
|---|---|
| 连接 | `JoinAnonAsync/JoinTokenAsync/JoinAccountAsync`，错误按 401/403/网络分档提示 |
| 双击频道 | `SelectChannelAsync(id)`；`canEnter=false` 时不发请求，弹 `无权进入该频道` |
| 右键加入收听 | `JoinChannelAsync(id)`；`canEnter=false` 时该项禁用 |
| 右键退出收听 | `LeaveChannelAsync(id)` |
| 上一/下一频道 | 在已加入且可发射的 voice 频道里循环，调 `SelectChannelAsync` |
| 手动 PTT | `RoomVoice.SetTalking(true/false)` + `PttController` 安全叠加 |
| 紧急静音 | `PttController.ForceOff("manual")`，再按一次恢复 |
| 设备下拉 | `AudioService.InputDevices/OutputDevices` |
| 测试音 | `AudioService.PlayTestTone()` |
| BGM 四按钮 | `BgmService.PlayAsync/PauseAsync/ResumeAsync/StopPlaybackAsync` |
| 曲库上传/删除 | `UploadAsync/DeleteAsync`（仅管理员可见） |
| 成员右键禁言/踢出/封禁 | `MuteAsync/KickAsync` |
| 成员右键授予身份 | `GrantRoleAsync/RevokeRoleAsync` |
| 权限管理页增删改 | `SaveRoleAsync/DeleteRoleAsync` |
| 频道编辑保存 | `SaveChannelAsync(..., role_ids)` |
| 设置保存 | `AppConfig.Save()` |

## 四、不可进入的频道怎么画

- 行文字灰（`#8A9098`），名字后加锁形标记（用矩形+缺口示意，不引入图标字体）
- 鼠标悬停时 Cursor 换成**禁止光标**（`Cursors.No`）
- 点击/双击弹提示 `无权进入该频道`
- 右键菜单里"加入收听/加入并发射"同样禁用并给出原因
- 行**仍然显示**人数与类型，不做隐藏

## 五、渲染与演示数据

- `--render ... demo` 继续用固定假数据（保留 `PrototypeState` 作为 demo 数据源，改名 `DemoState`）
- `--render ... api` 走真服务（用于联调出图）
- 两种模式共用同一套视图代码

## 六、验收

- publish 0 error；进程空闲内存 ≤120MB
- 连 49061 测试实例：登录→频道列表→点受限频道（禁止光标+提示）→管理员进受限频道成功
- 管理员在权限管理页新建角色、授予、删除，服务端状态随之变化（用 curl 复核）
- 断网/Wi-Fi 断开 → 顶栏红灯 + 遮罩重连，重连后频道关系恢复
