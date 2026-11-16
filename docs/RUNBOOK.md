# VTR 运维 Runbook · 1.4.0

现行规范见[设计 v1.3.1](design/VTR-Design-v1.3.1.md)，实施现状见 [STATUS](STATUS.md)，部署背景见 [server/README](../server/README.md)。命令在仓库根目录运行；端口：**生产 49060，隔离测试 49061**，测试脚本默认打 49061，两实例必须使用不同 SQLite DB 与音频目录，测试不得写入生产。

## 首个管理员

本机初始化（一次性，只在没有任何管理员时可用；会先自动备份数据库）：

```bash
# 环境变量与运行服务一致：VTR_DB、VTR_API_KEY、VTR_API_SECRET
export VTR_INIT_PASSWORD='<新管理员密码>'          # 只写环境变量，命令不打印密码
python3 -m server.vtr_control init-admin <管理员账号> --password-env VTR_INIT_PASSWORD
# 可选 --token 同时签发固定身份 Token（只在初始化时显示一次）
```

已有同名用户会提升身份；已存在任何管理员时再次初始化会被拒绝。之后客户端用该账号的「账号」登录（或 Token 登录）即出现管理页；WebUI `/admin` 同库同判定。

## 服务端启动

独立 Python 虚拟环境安装 `fastapi uvicorn`（仓库未锁定版本，部署记录实际版本）。公共配置：

```bash
export VTR_API_KEY='<LiveKit API key>'
export VTR_API_SECRET='<LiveKit API secret>'
export VTR_LK_HTTP='http://127.0.0.1:7880'
export VTR_LK_WS='wss://<media-host>'               # 客户端可达的 LiveKit WSS
export VTR_MEDIA_TTL='1800'
export VTR_SESSION_TTL='43200'
```

生产（目录预先创建并授权；Control HTTPS 由反向代理提供）：

```bash
export VTR_DB='/var/lib/vtr/vtr.db'
export VTR_AUDIO_DIR='/var/lib/vtr/audio'
python3 -m uvicorn server.vtr_control:app --host 127.0.0.1 --port 49060
```

隔离测试（独立 DB/音频目录，`VTR_ADMIN_PASSWORD` 仅供隔离实例复现旧行为）：

```bash
export VTR_DB='/var/lib/vtr/vtr-test.db'
export VTR_AUDIO_DIR='/var/lib/vtr/audio-test'
export VTR_ADMIN_PASSWORD='<isolated-test-admin-password>'
python3 -m uvicorn server.vtr_control:app --host 127.0.0.1 --port 49061
```

## 测试跑法

只打隔离实例 49061，严禁写生产。完整回归清单（本版 275 项 + 客户端全套）：

```bash
# 1) 服务端 unittest（临时 SQLite / 模拟媒体，55 项）
cd server && python3 -m unittest test_admin test_bgm_library test_bgm_state test_penalty test_relations test_roles

# 2) 隔离实例脚本（6 套 220 项；脚本内兜底管理员口令，不必 export）
for f in test_admin test_control test_anon_boundary test_multichannel test_exclusive_mute test_bgm; do
  python3 server/$f.py || exit 1
done

# 3) 客户端接线检查（6 套，Linux 可跑）
for t in UiLayoutCheck ClientStateCheck AdminWiringCheck AudioWiringCheck BgmWiringCheck SessionWiringCheck; do
  dotnet run --project tools/$t/$t.csproj -c Release || exit 1
done

# 4) 18 张 demo 渲染与 dist/batch9-renders 逐字节比对
rm -rf /tmp/vtr-renders && dotnet run --project tools/ScenePreview/ScenePreview.csproj -c Release -- /tmp/vtr-renders
python3 tools/ScenePreview/rasterize.py /tmp/vtr-renders
diff -rq /tmp/vtr-renders dist/batch9-renders

# 5) 发布构建 0 error 0 warning
dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o /tmp/vtr-publish

# 6) 客户端自检（Windows 上；对隔离或验收环境）
VTR.exe --selftest http://<control-url> <呼号>    # SELFTEST PASS + 退出码 0
```

## 客户端文件与备份

| 内容 | 位置 |
|---|---|
| 本地偏好 | `vtr.cfg`，与 `VTR.exe` 同目录（无明文凭据） |
| DPAPI 凭据 | `%LOCALAPPDATA%\VTR\credentials`（当前 Windows 用户加密，按服务器与认证方式散列命名） |
| 共享 BGM 缓存 | `%LOCALAPPDATA%\VTR\audio` |

服务端备份与回滚：

```bash
# 备份（停机窗口或 sqlite3 .backup 热备均可）
sqlite3 /var/lib/vtr/vtr.db ".backup /var/lib/vtr/backup-vtr-$(date +%F).db"
tar czf /var/lib/vtr/audio-backup-$(date +%F).tar.gz /var/lib/vtr/audio

# 回滚：停服务 → 还原 DB 与音频目录 → 起服务（见上）
```

`init-admin` 写库前也会自动备份。部署前先备份数据库与音频；配置文件放密钥并仅服务账号可读。

## 常见故障

| 现象 | 原因与处理 |
|---|---|
| VR 页报错 121 | OpenVR/SteamVR 运行时问题：确认已装 SteamVR，客户端与 SteamVR 同权限级别（都在普通用户或都在管理员），VDXR 用户检查运行时；点「重试」（客户端每 5 秒自动重试） |
| 语音不通（听不到/发不出） | 媒体走 UDP：核对设置页输入/输出设备；防火墙放行 LiveKit 媒体端口（按 participant 连接与实际 ICE/Mux 范围核对，不按 Room 数推算）；点「测试音」验证输出链路 |
| 连接测试 404 | 控制服务地址填错（结尾不带 `/`）或服务未起：`curl http://<地址>/healthz`；端口 49060 生产 / 49061 测试 |
| 登录「凭据错误」/403 | Token 过期或被撤销、账号密码错、认证方式被服务器关闭（匿名不受影响）；被封禁会明确提示 |
| 连接后掉线重连 | 控制服务 HTTP 失败会 1/2/4/8/15 s 退避重连；媒体房间独立重连，恢复后自动还原频道关系 |
| 配置丢失/损坏 | `vtr.cfg` 损坏时客户端用默认值启动不阻塞；重新设置即可，凭据不受影响（在 DPAPI） |
| 呼号重名 | 服务端自动加后缀区分，无需处理 |

## 客户端分发形态（1.5.3 起）

```
<安装目录>\
  VTR.exe             唯一需要双击的文件；运行时全部在 exe 内
  data\vtr.cfg        配置（首次启动/保存设置后生成；旧的 exe 旁 vtr.cfg 会自动搬进来）
  logs\vtr-client.log 运行日志（出错排查先看这里）
```

- 单文件自包含（`PublishSingleFile` + 原生库自解压），首次启动会解压到 `%TEMP%\.net\VTR\<hash>`，之后复用。
- 诊断：`VTR.exe --vrcheck`（OpenVR 是否可加载/头显是否在）、`VTR.exe --vrinputcheck`
  （动作清单、SteamVR 注册、控制器 profile、实时按键位；手柄按键没反应时先跑这个）、
  `VTR.exe --configcheck`（配置路径与呼号）。实机验证步骤见 `docs/VR-INPUT-VERIFY.md`。
  **这些诊断要在桌面会话里跑**：经 SSH 或计划任务启动的进程不在 SteamVR 的会话内，
  会得到 124，与真实故障无关。
- 默认呼号为空：首次启动弹「设置呼号」，未填写时点连接会再次弹窗，不会用任何占位呼号。

## LiveKit 部署现状

实际版本与配置以部署记录为准。必需核对项：服务端 API Key/Secret、客户端可达 WSS、媒体端口及实际 ICE 范围/Mux 与 NAT/防火墙、TURN。历史公网地址与旧测试记录不证明当前可用。
