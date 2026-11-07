> 历史资料，已失效，仅用于回溯；实施遵循 [v1.3.1](../../../design/VTR-Design-v1.3.1.md)。

# VTR 鉴权服务（vtr-token）

客户端不再手工贴 token：带上「服务器 + 房间 + 呼号 + 房间口令」，向这个服务换一张
短期 LiveKit Token（默认 12 小时），每次连接现取，过期问题从根上消失。

## 接口

```
POST /api/token   {"room":"vtr-poc","identity":"wolf-1","key":"<房间口令>"}
  → 200 {"token":"...","room":"vtr-poc","url":"ws://.../livekit","expires_at":1762...}
  → 403 房间不存在 / 口令错误
  → 429 请求太频繁

GET /healthz → {"ok":true,"rooms":2,"ttl":43200}
```

不存用户、不建房间、不记 token；`log_message` 被静默，避免口令进 journal。
每 IP 每分钟 30 次。口令用 `hmac.compare_digest` 常数时间比较。

## 部署（alpha）

```bash
mkdir -p /opt/vtr-token
cp vtr_token_api.py /opt/vtr-token/

# /etc/vtr-token.env，权限 600
VTR_API_KEY=<LiveKit key>
VTR_API_SECRET=<LiveKit secret>
VTR_ROOMS=vtr-poc=<房间口令>,vtr-test=<另一条>
VTR_TTL=43200
VTR_BIND=127.0.0.1
VTR_PORT=49033
VTR_WS_URL=ws://211.136.195.100:49031/livekit
```

`/etc/systemd/system/vtr-token.service`：

```ini
[Unit]
Description=VTR auto-auth token API (LiveKit)
After=network-online.target

[Service]
Type=simple
EnvironmentFile=/etc/vtr-token.env
ExecStart=/usr/bin/python3 /opt/vtr-token/vtr_token_api.py
Restart=on-failure
RestartSec=2
NoNewPrivileges=yes
PrivateTmp=yes
ProtectHome=yes
ProtectSystem=full

[Install]
WantedBy=multi-user.target
```

对外暴露走 frp（`/etc/frp/frpc.toml`）：

```toml
[[proxies]]
name = "vtr-api"
type = "tcp"
localIP = "127.0.0.1"
localPort = 49033
remotePort = 49033
```

## 已知限制

- 目前走纯 HTTP（49033），口令在传输中不加密。PoC 阶段用长随机口令 + 可随时轮换降低风险；
  正式版应放到 49030 的 HTTPS 后面，或给 frp 配 TLS。
- 口令放在客户端 `vtr.cfg` 里，分享配置文件等于分享口令。要换口令就改 env 后
  `systemctl restart vtr-token`，客户端改一行即可。
