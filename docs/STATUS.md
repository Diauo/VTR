# VTR 实施现状 · 1.4.0

日期：2026-11-12。遵循唯一规范 [设计 v1.3.1](design/VTR-Design-v1.3.1.md)，入口为[根 README](../README.md)，运维见 [Runbook](RUNBOOK.md)。本版为交付收口：不再新增产品功能，仅补齐首次运行呼号、配置持久化、`--selftest`、版本与打包。

## 已实现且验证

本轮全部实跑通过（2026-11-12，未连接生产 49060，未重启任何服务）：

| 验证项 | 结果 |
|---|---|
| 服务端 11 套测试 | **275 项全通过**：5 套 unittest 55 项（test_bgm_library/test_bgm_state/test_penalty/test_relations/test_roles）+ 6 套隔离实例脚本 220 项（test_admin.py 43 / test_control.py 28 / test_anon_boundary.py 50 / test_multichannel.py 46 / test_exclusive_mute.py 37 / test_bgm.py 16） |
| 客户端接线检查 6 套 | 全通过：UiLayoutCheck 149 229 断言 / ClientStateCheck 41 / AdminWiringCheck 83 / AudioWiringCheck 60 / BgmWiringCheck 2 072 / SessionWiringCheck 161 |
| 18 张 demo 渲染 | 与 `dist/batch9-renders` **逐字节一致**（ScenePreview + rasterize.py） |
| `dotnet publish` | 0 error 0 warning（win-x64 自包含） |
| `--selftest` | 对隔离实例 49061 实跑：join → channels → select → recipe → room → 1 s 静音帧 → upframes → cleanup 全 `SELFTEST PASS`，退出码 0；不可达地址退出码 1 |
| 打包 | `dist/release/VTR-1.4.0-win-x64.7z` 42 MB（≤55 MB），LZMA2 最高压缩，无 `*.pdb`、无测试工具，附 SHA256 |

产品功能（均已实现并有测试/接线检查覆盖）：

- **身份与登录**：首管理员本机初始化 `init-admin`；普通账号/Token 登录按角色返回 isAdmin（统一身份）；三种认证独立开关；首次运行呼号对话框（2–16 字，写入 `vtr.cfg`，已设置不再弹）。
- **频道与授权**：频道 CRUD、角色/RBAC、listen/transmit 授权、广播独占、软容量提示、配方（talk/listen/bindings）与多 Room 连接。
- **处罚**：全局禁言、移出服务器、24 h 封禁，同主体跨会话即时生效，匿名双指纹尽力防重复。
- **语音**：真实音频管线（48 kHz 采集 → 配方房间 → 上行），PTT 三源（键鼠/侧键/VR 映射）、距离门控、安全块（离线/无发射房间/无权限/禁言/设备丢失）、紧急静音 F12、按说话 ducking。
- **VR**：OpenVR 后台输入、四功能映射（发射/上一/下一/临时频道，左右手独立、组合消歧、借用归还）、SteamVR 121 自动重试与提示。
- **BGM**：客户端素材库/上传、播放/暂停/继续/停止/切曲/循环、revision 与服务器时间对齐、可靠数据包 + HTTP 校正、缓存 LRU、离线继续播放与重同步。
- **配置持久化**：`vtr.cfg` 覆盖地址、登录方式（无明文凭据）、呼号、输入/输出设备、PTT 键、VR 映射与临时频道、BGM 音量与本地收听、缓存上限、窗口尺寸；密码/令牌仅存 DPAPI `CredentialStore`。

## 代码存在但待验证

以下代码路径完整，但未在真实环境跑过，不能标"通过"：

| 项 | 待验证内容 | 位置 |
|---|---|---|
| Windows 真机渲染 | 离屏渲染已在 Linux 逐字节验证；Windows GDI 实际绘制与交互待现场确认 | `src/VTR/UI/PrototypeScene.cs` |
| SteamVR/OpenVR 实机 | 121 恢复、距离门控手感、VRChat 前台时后台 VR PTT、双手实际按键 | `src/VTR/Services/SteamVrControl.cs`、`VrInputService.cs`、`InputMapping.cs` |
| LiveKit 现场部署 | WSS/ICE/NAT/TURN、按 participant 核对端口、旧 JWT 过期边界、连接期间续签 | `server/vtr_control.py`、部署见 Runbook |
| 现场多人 | 60–80 人容量不设固定压测门槛，按运行观测；广播多成员 BGM 协作 | — |
| WebUI /admin | 与客户端同库同判定的现场使用 | `server/vtr_control.py` |

## 未实现

设计范围内尚未接线的项（UI 上已留入口，点击提示"此功能将在后续接入"）：

| 项 | 现状 |
|---|---|
| 开机自启 | 设置页有「开机自启」开关，未接线持久化 |
| 错误详情「复制」按钮 | 登录错误弹窗的复制按钮未实现 |

## 明确延后

设计明确不在本版验收范围：maxTransmitters/忙音、OSC、紧急广播、额外 WebSocket `/api/events`、复杂音频路由、缓存预取/30 天清理、频道模板/批量处罚/远端遥测；60–80 人容量不设固定压测门槛。

## 回归清单（本版验收固定跑）

```
服务端 11 套测试（275 项）：
  python3 -m unittest test_admin test_bgm_library test_bgm_state test_penalty test_relations test_roles   # 55 项
  python3 server/test_admin.py test_control.py test_anon_boundary.py test_multichannel.py test_exclusive_mute.py test_bgm.py  # 220 项，打隔离实例 49061
客户端接线检查：
  dotnet run --project tools/{UiLayoutCheck,ClientStateCheck,AdminWiringCheck,AudioWiringCheck,BgmWiringCheck,SessionWiringCheck}
18 张 demo 渲染：tools/ScenePreview + tools/ScenePreview/rasterize.py，与 dist/batch9-renders 逐字节比对
dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 --self-contained true   # 0 error 0 warning
客户端自检：VTR.exe --selftest <control-url> <callsign>   # SELFTEST PASS，退出码 0
```
