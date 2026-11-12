# VTR · Virtual Tactical Radio

给 VRChat 军事 RP 社团用的 Windows 桌面语音客户端：装 SteamVR 的玩家用手柄 PTT 按频道收听、单频道发射，广播频道可多人控 BGM；服务端是 Python FastAPI + SQLite + LiveKit，管理身份、频道、授权与处罚。**一分钟跑起来**：Windows 解压 `dist/release/VTR-1.4.0-win-x64.7z` 双击 `VTR.exe`（首次启动先设呼号，再填控制服务地址连接；详见 [交付说明](dist/release/VTR-交付说明-1.4.0.md)），无界面验收用 `VTR.exe --selftest <控制服务地址> <呼号>`。

本文档入口之外：[设计 v1.3.1](docs/design/VTR-Design-v1.3.1.md)（唯一规范）、[实施现状](docs/STATUS.md)（四分类与回归清单）、[Runbook](docs/RUNBOOK.md)（首个管理员、端口、测试、备份、常见故障）、[UI 功能矩阵](docs/FEATURE-MATRIX.md)、[前端交接](FRONTEND-HANDOFF.md)。

从源码构建：

```bash
# .NET 10 SDK（本仓库验证用 /root/.dotnet/dotnet）；Linux 交叉构建产生 Windows 客户端
dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o dist/vtr
# 服务端：独立 venv 装 fastapi uvicorn，环境变量见 docs/RUNBOOK.md 与 server/README.md
python3 -m uvicorn server.vtr_control:app --host 127.0.0.1 --port 49060
```

目录：`src/VTR/` 当前客户端（`Services/` 逻辑层已接完真数据，`UI/` 为自绘界面层），`server/vtr_control.py` 当前控制服务，`tools/` 诊断与回归工具，`runtime/` 原生运行库；`src/VTR.PoC/`、`server/vtr_token_api.py`、`UI-Dev/`、`ui/mockups/` 为历史参考。生产 49060 / 隔离测试 49061，测试默认打 49061，不写生产、不重启生产服务。
