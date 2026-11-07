# VTR · Virtual Tactical Radio

面向 VRChat 活动的 Windows 战术无线电：WinForms + .NET 10、SteamVR/OpenVR 后台输入、LiveKit SFU 与 Python VTR Control Service。普通频道多听单发，广播支持多名主动成员和共享 BGM；WebUI 管理服务器用户及授权，客户端提供现场操作与管理入口。

本文件是唯一文档入口。唯一现行规范为 **[设计 v1.3.1](docs/design/VTR-Design-v1.3.1.md)**；设计定稿不表示代码完成。其他现行说明遵循 v1.3.1，历史档案无规范效力。

最短阅读顺序：

1. [设计 v1.3.1](docs/design/VTR-Design-v1.3.1.md)：产品流程、管理员迁移、协议、输入安全及 T01–T36。
2. [UI 功能矩阵](docs/FEATURE-MATRIX.md)：七张草图、控件权限、空态与源码差距。
3. [实施现状与交接](docs/STATUS.md)：四类状态、代码入口、后续修改优先级及验证边界。
4. [运行与部署](server/README.md)：当前控制服务配置、构建运行及部署待验证项。

下一步代码工作：[计划](docs/NEXT-WORK-PLAN.md)。运维命令与文件位置见 [Runbook](docs/RUNBOOK.md)。

目录：`src/VTR/` 是当前客户端，`server/vtr_control.py` 是当前控制服务；`src/VTR.PoC/`、`server/vtr_token_api.py` 是历史验证实现。`UI-Dev/` 保留七张视觉参考（逐页链接见矩阵）；`ui/mockups/` 是视觉实验，不能覆盖产品规范。`tools/` 为诊断工具，`runtime/` 为原生运行库。

最短启动路径（需自行提供有效 LiveKit 配置，不使用历史公网地址作为可用性保证）：

```bash
# .NET 10 SDK；Linux交叉构建产生Windows客户端
 dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o dist/vtr
# Python环境与环境变量详见 server/README.md
 python3 -m uvicorn server.vtr_control:app --host 127.0.0.1 --port 49060
```

生产 49060，隔离测试 49061，测试脚本默认打 49061；二者必须使用不同的 SQLite DB 与音频目录，配置见[部署说明](server/README.md)。

Windows 启动发布目录的 `VTR.exe`，填写控制服务地址、呼号和服务器开放的认证方式，选择频道。SteamVR/OpenVR 追踪要求游戏与设备处于兼容的 SteamVR 路径，并核对进程权限级别；失追须安全停发。部署必须配置 Control HTTPS、LiveKit WSS/媒体端口及密钥，管理员统一身份迁移仍待开发，详见设计§2.1。不要把旧管理口令机制当成最终登录流程。

当前具有多 Room、三种认证、频道配方与 BGM 轮询等代码基础；统一管理员身份、暂停/继续、可靠数据通知及安全闭环仍有缺口。本轮仅做源码与文档核对，没有新增运行通过记录。[历史索引](docs/archive/README.md)保存设计、旧 Prompt、UI计划、PoC和性能资料；OpenVR [故障证据](docs/VTR-Incident/REPORT.md)及[运行时调查](docs/VTR-Multiruntime/HERMES-MULTIRUNTIME-2026-11-03.md)保留原路径以免影响诊断脚本，均为历史证据。

历史证据：[早期服务部署说明](docs/archive/history/server/README.md)仅供追溯，不作为现行启动入口。
