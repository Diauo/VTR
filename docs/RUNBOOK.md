# VTR 最小运维 Runbook

现行规范见[设计 v1.3.1](design/VTR-Design-v1.3.1.md)，实现缺口见 [STATUS](STATUS.md)，部署背景见 [server/README](../server/README.md)。下列命令在仓库根目录运行；未作现场部署验收。

## 首个管理员

现状：尚无可运行命令。设计 §2.1 要求本机离线或 loopback 维护工具，在没有有效管理员时创建正常账户/固定 Token 并原子设置 isAdmin；一次性随机初始化凭证成功即销毁，验证正常登录后关闭入口。初始化及恢复工具均待实现，不能把计划中的 CLI 当成已有命令。
当前 `VTR_ADMIN_PASSWORD` 是独立管理员口令，仅供隔离测试复现旧行为；统一管理员身份迁移待实现。

## 客户端文件

| 内容 | 位置 |
|---|---|
| 本地偏好 | `vtr.cfg`，与 `VTR.exe` 同目录 |
| 当前 Windows 用户 DPAPI 凭据 | `%LOCALAPPDATA%\VTR\credentials`，按服务器与认证方式散列命名 |
| 共享 BGM 缓存 | `%LOCALAPPDATA%\VTR\audio` |

## 服务端环境变量

生产 49060，隔离测试 49061，测试脚本默认打 49061。两实例必须使用不同 DB/音频目录；测试不得写入生产。

| 变量 | 当前用途 / 默认值 |
|---|---|
| `VTR_API_KEY` / `VTR_API_SECRET` | 必填 LiveKit API Key / Secret，仅存服务端 |
| `VTR_LK_HTTP` | 内部 RoomService HTTP，默认 `http://127.0.0.1:7880` |
| `VTR_LK_WS` | 客户端信令地址；代码默认历史公网 ws 地址，部署须显式配置有效 WSS |
| `VTR_DB` | SQLite，默认 `/var/lib/vtr/vtr.db` |
| `VTR_AUDIO_DIR` | 音频目录，默认 `/var/lib/vtr/audio` |
| `VTR_MEDIA_TTL` | 媒体 JWT 秒数，默认 `1800` |
| `VTR_SESSION_TTL` | 会话闲置秒数，默认 `43200` |
| `VTR_ADMIN_PASSWORD` | 当前独立管理口令，默认空（拒绝管理登录）；测试显式设置 |
| `VTR_PORT` | 仅直接执行 `python3 server/vtr_control.py` 时使用，默认 `49060`；下列 uvicorn 命令使用 `--port` |

独立 Python 虚拟环境安装 `fastapi uvicorn`，仓库未锁定依赖版本；记录实际版本。运行账号须能写对应 DB 和音频目录；启动前备份，限制密钥文件权限。

```bash
python3 -m venv .venv
. .venv/bin/activate
python3 -m pip install fastapi uvicorn
# 两实例各自的 shell 均需配置；替换占位值
export VTR_API_KEY='<LiveKit API key>'
export VTR_API_SECRET='<LiveKit API secret>'
export VTR_LK_HTTP='http://127.0.0.1:7880'
export VTR_LK_WS='wss://<media-host>'
export VTR_MEDIA_TTL='1800'
export VTR_SESSION_TTL='43200'
```

生产 shell（目录须预先创建并授权；Control HTTPS 由反向代理提供）：

```bash
export VTR_DB='/var/lib/vtr/vtr.db'
export VTR_AUDIO_DIR='/var/lib/vtr/audio'
python3 -m uvicorn server.vtr_control:app --host 127.0.0.1 --port 49060
```

隔离测试 shell（独立目录，使用测试 LiveKit 配置；先执行上述公共配置）：

```bash
export VTR_DB='/var/lib/vtr/vtr-test.db'
export VTR_AUDIO_DIR='/var/lib/vtr/audio-test'
export VTR_ADMIN_PASSWORD='<isolated-test-admin-password>'
python3 -m uvicorn server.vtr_control:app --host 127.0.0.1 --port 49061
```

## 五套测试

另开测试 shell，使用与测试服务一致的管理员口令与数据库路径。脚本会创建/修改数据；部分仍断言旧权限，须按现行规范调整，运行结果不能直接算 v1.3.1 验收。多频道脚本另有硬编码 LiveKit 地址，运行前核对其与隔离媒体环境一致。

```bash
export VTR_BASE='http://127.0.0.1:49061'
export VTR_TEST_DB='/var/lib/vtr/vtr-test.db'
export VTR_ADMIN_PASSWORD='<isolated-test-admin-password>'
curl --fail http://127.0.0.1:49061/healthz
python3 server/test_control.py
python3 server/test_anon_boundary.py
python3 server/test_multichannel.py
python3 server/test_exclusive_mute.py
python3 server/test_bgm.py
```

脚本虽有旧测试口令兜底，服务端默认口令为空；必须显式设置一致的 `VTR_ADMIN_PASSWORD`。本流程只打 49061，不重启生产 49060。

## LiveKit 部署现状

实际版本与配置待取得。必需核对项：服务端 API Key/Secret、客户端可达 WSS、媒体端口及实际 ICE 范围/Mux 与 NAT/防火墙、TURN。端口按 participant 连接核对，不按 Room 数推算；历史地址和旧测试记录不证明当前可用。
