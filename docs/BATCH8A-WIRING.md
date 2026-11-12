# 第八批 A：客户端接真数据 —— 会话与频道

只做「能连上去、能看到真频道、能真的进频道」，管理页与角色编辑留到 8B。

## 1 ControlClient 补齐（只加方法，不改已有签名）

```csharp
Task<List<ChannelRow>> ChannelsAsync();        // GET /api/channels?sid=
Task<List<MemberRow>> MembersAsync();          // 已有则复用
Task<RoleInfo[]> RolesAsync();                 // GET /api/roles（8B 用，先加好）
```

解析新增字段：`canEnter`、`canTransmit`、`roleIds`、`kind`、`online`、`softLimit`、
`permissions.listen/transmit/manage`；`join` 回执的 `user.roles`、`user.isAdmin`。

## 2 状态容器

新建 `src/VTR/UI/AppState.cs`（原型里的 `PrototypeState` 改名 `DemoState` 只给 `--render demo` 用）：

```csharp
sealed class AppState {
    public JoinResult? Session;
    public List<ChannelRow> Channels = new();
    public List<MemberRow> Members = new();
    public List<RoleInfo> Roles = new();
    public string? TxChannelId;
    public HashSet<string> Listening = new();
    public string Status = "";
}
```

刷新：`ChannelsAsync` 500 ms、`MembersAsync` 1000 ms，仅在已连接时跑；断线停表。

## 3 视图接数据

- 左栏频道列表 = `AppState.Channels`（**全部**，含 `canEnter=false`），分区仍按 kind
- 无权限行：文字灰 + 锁标记 + 悬浮 `Cursors.No` + 点击弹 `无权进入该频道`
- 双击/回车：`SelectChannelAsync(id)`；成功后刷新频道与成员
- 右键「加入收听 / 退出收听」：`JoinChannelAsync` / `LeaveChannelAsync`；无权限项禁用并注明原因
- 顶栏：`已连接` + 自己的呼号与角色（`呼号 · 角色名`，无角色显示 `无身份`）
- 右栏成员：真实列表，说话中用强调色电平条（事件来自 `RoomVoice`）
- 底栏：PTT 状态、BGM 状态、缓存、SteamVR —— 有真实来源就用，没有就保持 `—`

## 4 登录与重连

- 登录页三种方式真的调 `JoinAnonAsync / JoinTokenAsync / JoinAccountAsync`
- 失败按状态码分档：401 凭据错误、403 被封禁/无权限、其它网络错误
- 断线：顶栏红灯 + 半透明遮罩「连接中断，正在重连」，退避 1/2/4/8/15 s；重连成功恢复频道关系

## 5 保留

- `--render demo` 仍用假数据、仍能出全部屏；`--render api` 走真服务
- 所有布局、配色、尺寸、视图切换**一行不改**

## 6 验收

- 连 49061：匿名登录成功，左栏出现真实频道（含受限的灰行），双击受限 → 提示且不发请求
- 管理员账号进受限频道成功（服务端已支持直通）
- 断网 10 s 再恢复：顶栏红→绿，频道关系自动恢复
- publish 0 error；空闲私有工作集 ≤120 MB
