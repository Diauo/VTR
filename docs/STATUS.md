# VTR 1.0 进度与交接

**日期：** 2026-11-05
**仓库：** `/root/workspace/vtr`（master）
**已部署：** PC `D:\Program\VTR-1.0`（客户端）、ALPHA `vtr-control.service`（控制服务）

---

## 一、现在能跑通的（已实测）

| 能力 | 状态 | 证据 |
|---|---|---|
| 多 Room 并行 | ✅ | 单进程 12 Room 通过；Windows 客户端 3 Room 稳定（66 MB） |
| 匿名 / 固定 Token / 账号密码 | ✅ | 服务端 19 项端到端测试全过 |
| 频道 = 房间 + 绑定配方 | ✅ | 客户端按配方连 1 通话 + N 广播 |
| 广播频道隔离 | ✅ | 未绑定频道拿不到 token |
| 中文呼号 | ✅ | 端到端用例 `测试员·甲` |
| PTT 多路发射 | ✅ | SetTalking → Mute/Unmute，上行帧计数验证 |
| 成员列表 | ✅ | 服务端 ListParticipants 聚合，3 s 轮询 |
| 禁言 / 移动 / 踢出 24h | ✅ | 客户端右键菜单 + 服务端权限校验 |
| 频道增删与绑定 | ✅ | `/admin` 网页（`http://127.0.0.1:49060/admin`） |
| 分发体积 | ✅ | 7z 41 MB（目标 ≤50MB） |
| BGM 服务端 | ✅ | 上传/列表/下载/播放状态，14 项测试全过 |
| BGM 客户端 | ⚠️ 已接入未实机验证 | 播放列表窗口、缓存（200MB/服务器下发）、按服务器时间同步、PTT 自动压低 |

## 关于 UI（2026-11-05 重写）

客户端界面按方案 A 全量重写：无边框窗口、全自绘、按逻辑像素布局（DPI 自适应），
不再使用任何原生 WinForms 控件。主窗口只有三块：左侧频道栏 / 中间频道上下文 / 底部 PTT 坞，
右上角两个图标分别打开事件抽屉和设置。

- 设计规范：`docs/UI-DESIGN.md`
- 三方案对照与截图：`ui/mockups/`（`shot-final.png` 是实机截图）
- 远程核对方式：`VTR.exe --shot D:\Program\x.png [api地址]`

## 二、还没做的（按优先级）

1. **BGM 客户端实机验证**：代码已接（BgmForm + BgmService），但还没在 PC 上真放一首歌验证同步与缓存
2. **断线自动重连**：目前单房失败只记日志，没有指数退避重连
3. **配方热更新**：服务端没有 WS 推送，客户端靠切频道重新拉配方
4. **OSC**：VRChat 参数入口未接
5. **WebUI 用户/授权管理**：现在只有频道 CRUD，用户与 grant 还得用 API
6. **客户端频道管理**：设计要求客户端也能建/改频道，目前只有网页
7. **无线电音效链**：发射端带通/压缩/底噪未做

## 三、怎么启动 / 测试

**服务端（ALPHA）**
```bash
systemctl status vtr-control          # 生产：127.0.0.1:49060，公网 49091，DB /var/lib/vtr/vtr.db
systemctl status vtr-control-test     # 测试：127.0.0.1:49061，DB /var/lib/vtr/vtr-test.db
curl http://127.0.0.1:49060/healthz
```

**跑测试要用测试实例**（否则会往生产库里塞垃圾频道）：
```bash
cd /root/workspace/vtr/server
VTR_ADMIN_PASSWORD=test-admin-99 python3 test_control.py   # 默认打 49061
VTR_ADMIN_PASSWORD=test-admin-99 python3 test_bgm.py
```

**客户端（PC）**
```
D:\Program\VTR-1.0\VTR.exe
```
- 控制服务地址默认 `http://211.136.195.100:49091`
- 认证选“匿名”，填呼号，点连接 → 自动进入第一个频道
- 无界面自检：`VTR.exe --selftest http://211.136.195.100:49091 呼号`

**上线前要改的默认值**
- 管理员口令：`/etc/systemd/system/vtr-control.service` 里的 `VTR_ADMIN_PASSWORD`
- 服务端种子频道（公共频道 / 全体广播）是首次启动自动建的，之后在 `/admin` 里改

## 四、环境变更记录

| 项 | 变更 | 备份 |
|---|---|---|
| LiveKit `port_range` | 8 → 40 端口（49032-49071） | `*.bak-vtrspike-*` |
| frpc | 新增 32 条 UDP 代理 + `vtr-control` TCP（公网 49091） | `frpc.toml.bak-vtrspike-*` |
| systemd | 新增 `vtr-control.service` | — |
| 数据库 | `/var/lib/vtr/vtr.db`（SQLite） | 直接复制备份 |
| 音频缓存目录 | 客户端 `%LOCALAPPDATA%\VTR\audio`（尚未启用） | — |

## 五、下一步（接手就能做）

1. BGM：`POST /api/channels/{id}/audio` 上传、`/playback` 状态、客户端下载缓存 + 同步播放
2. 重连：RoomVoice 里对失败的房间做指数退避（1/2/4/8/15 s）
3. WebUI 补用户与授权表单
4. OSC：`/avatar/parameters/VTR_PTT` + `VTR_RadioSlot`
