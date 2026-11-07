# 第一批实施：P0-A 统一管理员身份

规范：`docs/design/VTR-Design-v1.3.1.md` §2、§2.1。计划：`docs/NEXT-WORK-PLAN.md` 第一批。
**只做这一批，不要顺手改权限处罚、配方、BGM、输入、UI。**

## 1. 数据模型

- `users` 表加 `is_admin INTEGER NOT NULL DEFAULT 0`；迁移幂等（`PRAGMA table_info` 检测后 ALTER）
- 保留 `admin_sessions` 表用于过渡期兼容读取，但不再作为日常管理入口
- 初始化：新增 CLI `python3 -m server.vtr_control init-admin <username> [--token]`
  - 仅在**当前没有任何 is_admin=1 用户**时允许执行，否则报错退出（幂等保护）
  - 已存在同名用户则提升为管理员；不存在则创建并设置密码（交互输入或 `--password-env` 读取环境变量）
  - 成功后打印一句话说明，不打印密码
  - 在无参数启动时（`uvicorn`）不得自动创建管理员

## 2. 会话与登录

- `POST /api/session/join` 响应新增：`user.isAdmin`、`authModes`（`{anon,token,account}` 三个布尔）、`serverName`
- 新增 `GET /api/server/info`（无需认证）：返回 `{ok, name, authModes, audioCacheLimitMB, version}`，供登录页使用
- 认证开关：`settings` 表新增 `allow_anon`（已有）、`allow_token`、`allow_account`，缺省均 true；join 时按开关拒绝并返回 403 与明确 detail
- `is_admin` 判定统一为：`x-vtr-admin`/旧 Cookie 映射到有效用户会话，或请求携带有效 `sid` 且该用户 `is_admin=1`

## 3. 管理接口收敛（关键）

所有 `/api/admin/*` 只允许服务器管理员，删除下列旁路：

- `admin_kick`：删除 `has_sys(..., 'member.kick')` 放行
- `admin_mute` / `admin_move`：删除按频道 `manage` 放行
- 音频上传/删除：删除 `manage` 放行，改 `require_admin`
- 频道 CRUD：已是 admin，确认没有其它旁路

客户端隐藏按钮不算权限控制，服务端必须拒。

## 4. 客户端

- `ControlClient`：删除 `AdminLoginAsync` 与相关 DTO；用 `isAdmin` 字段驱动管理入口显隐
- `ConnectDialog`：去掉管理凭证输入段（保留三种登录方式）
- `ChannelEditorDialog` / `MembersDialog` / `BgmForm` 的上传删除入口：改为读 `isAdmin`，非管理员不显示
- 新增 `ControlClient.ServerInfoAsync()` 并在连接窗使用 `authModes` 控制三种方式是否可选
- 任何管理调用收到 401/403 时提示“需要服务器管理员”，不弹二次登录

## 5. 兼容与迁移

- 旧 `admin_sessions` 记录：保留读取 30 天过渡；`init-admin` 执行后旧口令登录返回 410 并提示用正常账号
- WebUI `/admin`：登录改为普通账号（`/api/session/join` + Cookie），页面逻辑可暂用现有实现，但鉴权必须走同一 `is_admin`
- 迁移不得丢数据；写库前自动备份 `vtr.db.bak-<ts>`（仅当文件存在）

## 6. 验收（必须自己跑）

- 新增 `server/test_admin.py`：T01/T02/T03/T24/T34 对应断言，至少覆盖
  - 普通用户调每个管理接口都 403（逐一枚举路由，不只测一个）
  - 持有旧 `member.kick`/`can_manage` 的普通用户仍然是 403
  - `init-admin` 幂等：第二次执行被拒绝
  - `join` 返回 `isAdmin`、`authModes`；三种认证开关关闭时 login 被拒
  - `/api/server/info` 200 且字段完整
  - 旧 `admin_sessions` 兼容读取仍可用；`init-admin` 后旧口令登录 410
- 现有五套测试必须继续全 PASS；因规范变化需要调整的断言，必须同步改并在 commit message 说明
- 只打测试实例 49061 / `/var/lib/vtr/vtr-test.db`，不碰生产 49060

## 7. 交付

- 一次提交，message 英文，说明“统一管理员身份 + 管理接口去旁路 + server/info + init-admin”
- 不改其它批次的功能；不新增依赖；不改 `--render` 用法
- 无法验证的写“待验证”，不要声称通过
