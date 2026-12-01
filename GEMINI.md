# VTR · Gemini 工作区入口

这是一个 Windows WinForms（.NET 10）+ Python FastAPI 的战术无线电项目。先读 `docs/PC-WORKSPACE.md`，再动代码。

## 环境

- SDK：`E:\workspace\dotnet\dotnet.exe`（10.0.403）。系统只有 8/9，编不了 `net10.0-windows`。
- 仓库：`E:\workspace\vtr`。构建：`E:\workspace\dotnet\dotnet.exe build src\VTR\VTR.csproj -c Release`。
- 回归：`tools\UiLayoutCheck`（151805 项，改 UI 必跑）、`ClientStateCheck`、`SessionWiringCheck`、`AdminWiringCheck`。

## 规则

- UI 是极简线框：矩形/直线/圆/文字，无渐变圆角阴影图标；150% 缩放、1680x1140 是基准。
- 所有可点元素必须有 `Hit`；新增文案要同步断言。渲染路径禁止网络请求。
- 不改生产/测试服务器，不提交令牌、`.env`、数据库、日志、`vtr.cfg`。
- 大改前读 `docs/UI-v1.5-三栏重构.md`、`docs/SPEC-*.md`；开分支开发。

## 验收

`VTR.exe --render D:\x\lobby.png 1680x1140 1.5 demo --screen lobby` 能出图，且与改动意图一致。
