# VTR 前端交接说明（给做 GUI 的人）

这份文档只讲三件事：这是什么、怎么跑起来、你能改哪一层。

## 一句话

VTR 是给 VRChat 军事 RP 社团用的 Windows 桌面语音客户端。玩家戴着 VR 头显，用 SteamVR 手柄控麦，
按频道收听、单频道发射，频道可绑定广播播放 BGM。活动规模 60–80 人。

**客户端已由 99 接完真数据：登录、频道、成员、角色/管理、真实音频管线、BGM 客户端库、VR 四功能映射、
配置持久化与 `--selftest` 全部接通（服务端 275 项测试 + 6 套客户端接线检查全绿，1.4.0 已打包）。
当前自绘 UI 层（GDI 画布）可整体替换——`src/VTR/UI/**` 与主窗体是你的自由区。**

## 技术栈

- 客户端：.NET 10 WinForms（x64，自绘 GDI），LiveKit 负责语音，OpenVR 读手柄，NAudio 放音频
- 服务端：Python FastAPI + SQLite，签发 LiveKit Token、管频道/权限/关系/BGM
- 实时：LiveKit SFU，一个频道一个 Room；BGM 状态用可靠数据消息 `vtr.bgm.state`

## 目录

```
src/VTR/           客户端
  Services/        ← 逻辑层，直接调用，不要重写
    ControlClient.cs   登录/频道/关系/成员/管理/BGM 的 HTTP 封装
    RoomVoice.cs        多 Room 语音、PTT 静音/取消静音
    BgmService.cs       下载/缓存/播放/进度/数据消息订阅
    PttController.cs    距离门控与安全块
    InputMapping.cs     四槽映射（发射/上一/下一/临时频道）
  Config/          AppConfig（vtr.cfg）、CredentialStore（DPAPI）
  UI/              当前界面层 ← 这一层你可以整个替换
  Selftest.cs      --selftest 无界面回归（验收用，别删）
server/            服务端 + 11 套测试（275 项）
docs/              设计规范、功能矩阵、STATUS、Runbook
UI-Dev/            七张 UI 草图（视觉参考）
tools/             接线检查/离屏渲染/自检镜像等回归工具
```

## 跑起来

客户端：

```
dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=false -o dist/vtr
dist/vtr/VTR.exe
```

首次启动先弹呼号设置（2–16 字，写入 `vtr.cfg`），登录页填控制服务地址即可匿名连接。
无界面验收：`VTR.exe --selftest <控制服务地址> <呼号>`，输出 `SELFTEST PASS` 且退出码 0 为通过。

服务端（本地起一份测试实例）：

```
cd server
set -a && . /etc/vtr-token.env && set +a     # VTR_API_KEY / VTR_API_SECRET
export VTR_DB=/tmp/vtr-dev.db VTR_PORT=49061 VTR_LK_HTTP=http://127.0.0.1:49031/livekit
python3 -m uvicorn vtr_control:app --host 127.0.0.1 --port 49061
```

线上服务：`http://211.136.195.100:49091`（客户端服务器地址填这个）。
管理员用账号或令牌登录即可获得 `isAdmin`（服务端 `init-admin` 初始化，见 docs/RUNBOOK.md）。

## 离屏渲染（重要）

没有显示器也能验收界面：

```
VTR.exe --render out.png 1120x760 1.0 demo --screen lobby
```

参数：`<输出路径> <宽x高> <缩放> [demo|api] [--screen login|lobby|broadcast|vr|members|bgm|settings|admin]`

Linux 上等价走 `tools/ScenePreview` + `rasterize.py`（当前 18 张 demo 渲染与 `dist/batch9-renders` 逐字节一致，
是改 UI 后必须重跑的回归）。要求：1120×760 基准、最小 960×700、150% 缩放不重叠不裁切。

## 你的自由度

- `src/VTR/UI/**` 和主窗体可以整个替换、重写、推翻（`Selftest.cs` 与 `Services/**` 除外）
- 视觉风格、信息架构、交互方式你自己定
- 可以给 Services 加方法，但**不要改已有方法的签名**（服务端、`--selftest` 和接线检查依赖它们）
- 不要改 `server/`（服务端 275 项测试是独立回归，改表结构/协议要先过设计）

## 必须对应上的功能（来自设计规范）

1. 登录：匿名 / 令牌 / 账号三种，按服务器 `authModes` 启停；首次运行呼号对话框
2. 多频道收听、单频道发射：双击频道=加入并设为主频道；右键=只加/退收听
3. 广播频道是独占频道：进入清空其它关系，期间右键其它频道置灰；双击普通频道自动退出广播
4. 广播内多名成员可协同控制 BGM（播放/暂停/继续/停止/切曲/循环，服务器时间对齐）
5. 成员列表：谁在说话、被禁言标记、管理员右键禁言/解除/踢出/封禁/移动
6. VR 控制：手柄示意图、四槽映射、进入/退出距离、去抖、反馈档位、临时频道借用
7. 管理员：频道增删改、绑定编辑、角色与授权、BGM 上传删除；普通用户看不到这些入口
8. 状态：连接/成员/BGM/PTT 来源；空态、加载、错误、断线重连都要有呈现

细节以 `docs/design/VTR-Design-v1.3.1.md` 和 `docs/FEATURE-MATRIX.md`（含代码位置列）为准，
接口以 `docs/API-SURFACE.txt` 和 `server/vtr_control.py` 为准。

## 提交前

```
cd server && python3 -m unittest test_admin test_bgm_library test_bgm_state test_penalty test_relations test_roles
for t in UiLayoutCheck ClientStateCheck AdminWiringCheck AudioWiringCheck BgmWiringCheck SessionWiringCheck; do dotnet run --project tools/$t -c Release; done
dotnet run --project tools/ScenePreview -c Release && python3 tools/ScenePreview/rasterize.py && diff -rq dist/batch9-renders …
dotnet publish ...                       # 0 error 0 warning
VTR.exe --selftest <控制服务地址> <呼号>   # SELFTEST PASS
```
