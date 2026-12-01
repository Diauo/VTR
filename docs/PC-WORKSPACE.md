# PC 工作区交接（Gemini 继续开发）

日期：2026-11-19。基线：`master`，版本 1.7.1。接收方无需访问 Linux 主机，所有路径都在本机成立。
本文是给接手 UI/功能开发的 agent 的操作说明；产品规范见 `docs/design/`、`docs/UI-v1.5-三栏重构.md` 与 `docs/SPEC-*.md`。

## 一、这台机器上的目录

```
E:\workspace\vtr\           仓库根目录（git clone 自 vtr.bundle）
E:\workspace\dotnet\        .NET SDK 10.0.403（本机 8/9 SDK 编不了 net10.0-windows）
```

- 双击/命令行都从 `E:\workspace\vtr` 开始；`dotnet` 用 `E:\workspace\dotnet\dotnet.exe`。
- 仓库里不应出现 `vtr.cfg`、`.env`、令牌、数据库或构建产物（`.gitignore` 已覆盖）。

## 二、先跑通，再改

```bat
cd /d E:\workspace\vtr
E:\workspace\dotnet\dotnet.exe build src\VTR\VTR.csproj -c Release
E:\workspace\dotnet\dotnet.exe run --project tools\UiLayoutCheck -c Release
E:\workspace\dotnet\dotnet.exe run --project tools\ClientStateCheck -c Release
```

构建 `0 error` 是交接成功的门槛。UI 断言当前基线：`UiLayoutCheck 151805`、`ClientStateCheck 41`、
`AudioWiringCheck 60`、`BgmWiringCheck 1898`、`AdminWiringCheck 93`、`SessionWiringCheck 173`；
这些数字之后会随功能变化，但**改 UI 后必须仍全绿**。

渲染验收（不连服务器）：

```bat
src\VTR\bin\Release\net10.0-windows\win-x64\VTR.exe --render D:\x\lobby.png 1680x1140 1.5 demo --screen lobby
```

用户屏幕缩放 150%，UI 基准就是 `1680x1140 @1.5`，最小窗口 960x700 也要能看。

## 三、服务端本地跑法（可选，不影响纯 UI 工作）

```bat
cd /d E:\workspace\vtr
python -m venv .venv
.venv\Scripts\python -m pip install fastapi uvicorn
set VTR_DB=E:\workspace\vtr\.dev\vtr.db
set VTR_AUDIO_DIR=E:\workspace\vtr\.dev\audio
.venv\Scripts\python -m uvicorn server.vtr_control:app --host 127.0.0.1 --port 49061
```

测试：`cd server && python test_roles.py` 等；测试默认打 `127.0.0.1:49061`，不要指向生产 49060。
生产/测试实例都在 Linux 主机上，PC 只做开发；部署由原负责人打包（单文件 `VTR.exe` + `data\`/`logs\`）。

## 四、UI 规则（不要推翻）

- 极简线框：只用矩形、直线、圆、文字；按钮=描边矩形，按下=实心，禁用=灰框灰字；无渐变/圆角/阴影/图标。
- 三栏常驻：左栏频道树（280）、中栏当前上下文卡片、右栏全体成员（260）；顶栏只留 大厅/VR/设置/权限管理。
- 交互语义：双击语音频道＝加入并发射；广播之间切换走 `select-channel`；普通收听者只显示为「听 N」，不算加入广播；管理员可拖动频道排序。
- 所有可点元素必须有 `Hit`，新文案写进 `PrototypeScene`，同时更新对应断言；不要在渲染路径里做网络请求。

## 五、当前状态与已知缺口

- 版本 1.7.1；最近在做：频道切换语音播报延迟、麦克风监听走效果链、电台音效（walkie-talkie / Combine）、按频道立体声像、临时频道。
- `docs/STATUS.md` 停留在 1.4.0，是历史快照；以 `git log` 和 `docs/SPEC-*.md` 为准。
- 待真机确认：SteamVR/OpenVR 输入、现场多人、LiveKit NAT/TURN、Windows GDI 与 150% 缩放的字体表现。
- 客户端发布形态：单文件自包含，根目录只有 `VTR.exe`；配置在 `data\vtr.cfg`，日志在 `logs\vtr-client.log`。

## 六、禁区

1. 不把管理员令牌、LiveKit secret、房间口令、`.env`、数据库写进仓库或提交。
2. 不重启/不改生产服务（49060）与隔离测试服务（49061）；PC 上开发只跑本地实例。
3. 不删 `src/VTR.PoC/`、`server/vtr_token_api.py` 等历史参考，除非用户明确要求。
4. 大改 UI 前先看 `docs/UI-v1.5-三栏重构.md` 与最新 `SPEC-*.md`，并在提交信息里写清影响的断言。

## 七、第一步

1. `git log --oneline -5` 确认在 1.7.1 之后没有漏拉的分支。
2. 跑第二节的三条构建/断言命令。
3. 读 `docs/UI-v1.5-三栏重构.md` 与 `docs/SPEC-announce-latency-and-monitor-fx.md`。
4. 产出改动前先用 `git switch -c feat/<主题>` 开分支，别直接推 `master`。
