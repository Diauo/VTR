# VTR Control Service 运行与部署

遵循[唯一设计 v1.3.1](../docs/design/VTR-Design-v1.3.1.md)，当前能力及缺口以[STATUS](../docs/STATUS.md)为准。本文描述现有程序启动方式，不表示最终协议已经实现。早期房间口令换Token的[PoC服务说明](../docs/archive/history/server/README.md)仅用于历史实现。

当前入口为 `server/vtr_control.py`（FastAPI、Pydantic、SQLite、uvicorn），媒体仍由 LiveKit 提供。用独立Python虚拟环境安装 `fastapi uvicorn`；此仓库未锁定Python依赖，部署时记录实际版本。本轮未安装或验证环境。

生产 49060，隔离测试 49061，测试脚本默认打 49061；二者必须使用不同的 SQLite DB 与音频目录，完整双实例命令和环境变量清单见 [Runbook](../docs/RUNBOOK.md)。

以下为隔离测试实例，在仓库根目录设置环境变量后启动（占位值需替换，服务端密钥不得给客户端）：

```bash
export VTR_API_KEY='<LiveKit API key>'
export VTR_API_SECRET='<LiveKit API secret>'
export VTR_LK_HTTP='http://127.0.0.1:7880'
export VTR_LK_WS='wss://<media-host>'
export VTR_DB='/absolute/writable/path/vtr-test.db'
export VTR_AUDIO_DIR='/absolute/writable/path/vtr-test-audio'
export VTR_ADMIN_PASSWORD='<isolated-test-admin-password>'
export VTR_MEDIA_TTL='1800'
export VTR_SESSION_TTL='43200'
python3 -m uvicorn server.vtr_control:app --host 127.0.0.1 --port 49061
curl http://127.0.0.1:49061/healthz
```

当前媒体TTL默认1800秒、普通会话闲置期限43200秒；设计建议更短媒体TTL须配套续签及重连验证后启用，不能只改环境值。`VTR_ADMIN_PASSWORD` 是当前代码的独立管理员口令入口，仅供隔离实例复现旧行为；生产统一身份迁移尚待实现，不能作为最终日常管理方案。首管理员安全初始化和旧头/Cookie迁移严格按设计§2.1开发，不存在已可运行的新初始化命令。

运行用户需能写SQLite目录及音频目录：当前 `_audio_dir` 使用 `VTR_AUDIO_DIR`（默认 `/var/lib/vtr/audio`）。部署前备份数据库与音频，限制文件权限。systemd应指定相同虚拟环境、工作目录、EnvironmentFile，运行uvicorn并配置自动重启；配置文件放密钥并仅允许服务账号读取。生产通常监听loopback，由反向代理提供Control HTTPS及/admin。LiveKit须提供客户端可达WSS及正确媒体/NAT/TURN/防火墙配置；按participant连接与实际ICE范围/Mux模式核对，不按Room数量计算端口。旧公网IP、端口映射和证书故障是历史观测，当前可用性待验证。

客户端在.NET 10 SDK环境构建：

```bash
dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o dist/vtr
```

在Windows保留完整发布目录，启动VTR.exe。选择Control服务地址及开放认证方式，选频道；通过SteamVR/OpenVR检查追踪，切换输入/输出设备后先验证PTT安全关闭。启动失败检查日志、原生库、设备和权限级别，不用历史PoC房间口令流程代替当前Control登录。

测试只对隔离实例/独立数据库运行；检查每个server/test_*.py的BASE/地址和管理员设置再执行，部分脚本使用旧权限合同，应按v1.3.1更新。严禁把测试数据写入生产。当前/admin静态页与API存在，但users.isAdmin、安全Cookie、暂停/继续及可靠消息未实现；不能据页面可打开声称验收通过。


Batch 1 管理员初始化（先备份现有库，命令也会在写库前自动备份）：

```bash
# 使用与隔离服务相同的 VTR_DB、VTR_API_KEY、VTR_API_SECRET。
# VTR_DB 必须为 /var/lib/vtr/vtr-test.db，服务端端口为 49061。
# 在环境变量 VTR_INIT_PASSWORD 中设置新密码，命令不会打印密码。
python3 -m server.vtr_control init-admin test-admin --password-env VTR_INIT_PASSWORD
# 可选 --token 同时签发固定身份 Token；只在初始化时显示一次。
```

已有同名用户会提升身份；存在任何管理员时再次初始化会被拒绝。
正常启动不会创建管理员。客户端与 WebUI 使用普通账号登录，旧共享口令入口返回 410。
有用户映射的旧 admin_sessions 仅在迁移后 30 天内兼容读取，并复核对应有效用户会话。
无用户映射的旧共享口令会话不能授予管理权。
五套既有测试改用 VTR_ADMIN_USER（默认 test-admin）及 VTR_ADMIN_PASSWORD 登录普通账号；
BGM 上传测试改为管理员凭证，频道 manage 不再授权素材管理。
执行 `python3 server/test_admin.py` 验证新增管理员合同，然后执行其余五套测试。

本批当前验证：.NET 10 客户端构建通过（既有 OpenVR nullable 警告），Python 语法检查通过。
49061 的六套集成测试均因当前执行沙箱禁止 socket 而无法连接，待验证；
沙箱也禁止写入 /var/lib/vtr/vtr-test.db。未重启或访问生产实例，尚未提交。

Batch 2 服务端处罚：每次签发媒体凭证重查会话、认证方式、用户状态、凭据、封禁、
成员关系、收听/发射权限及广播绑定。会话到期边界为 `last_seen + SESSION_TTL <= now`，
有效请求续期；禁言仍可收听与切台，解除只恢复发布权限，不发送开麦/PTT 指令。
禁言与踢出覆盖同一用户全部会话；匿名按完整设备指纹覆盖。
匿名必须同时上报有效 device（MAC）和 hwid 才能绑定设备；缺任一分量时
`deviceBound=false`、`banScope=session`，响应带 deviceBindingWarning，
处罚无法阻止新匿名会话重新登录。设备指纹来自客户端上报，不表示硬件认证。

运行 `python3 server/test_penalty.py` 可在临时 SQLite 上执行服务端验收，LiveKit 调用被模拟。
当前 8 项通过；六套既有集成测试均尝试访问 49061，但被沙箱禁止 socket 创建
（Operation not permitted），未能验证回归及真实 LiveKit 踢出/发布撤权。
客户端音轨重建与 PTT OFF 验收留第三批。本批未提交，未访问生产。
