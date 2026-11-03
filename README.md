# VTR · 虚拟战术无线电（PoC 0.4）

VRChat 社团用的战术无线电语音客户端。PoC 目标：两名真实玩家通过 LiveKit 完成双向语音，
用「手柄靠近头显」触发 PTT，全程不切出 VRChat。

## 技术栈

| 组件 | 选型 |
|---|---|
| 语言 / 框架 | C# / .NET 10（net10.0-windows） |
| 界面 | WinForms（自绘深色，不引第三方 UI 框架） |
| RTC | Livekit.Rtc.Dotnet 0.1.4（社区 SDK，netstandard2.1，含 win-x64 原生 FFI） |
| 音频 | NAudio（WaveIn/WaveOut + MixingSampleProvider） |
| VR | OpenVR 官方 C# 绑定（ValveSoftware/openvr，`third_party/openvr_api.cs`） |
| 发布 | win-x64 self-contained |

## 目录

```
src/VTR.PoC/
  Program.cs                 入口
  MainForm.cs                界面 + 编排
  Services/VrInputService.cs OpenVR 后台姿态/按键
  Services/RuntimeDetector.cs 读 OpenXR ActiveRuntime，判断游戏是否真走 SteamVR
  Services/TokenClient.cs    向鉴权服务换 token
  Services/SteamVrControl.cs 一键重启 SteamVR（命名空间卡死时）
  Services/PttController.cs  距离迟滞 + 去抖状态机
  Services/AudioService.cs   48k 单声道采集 / 混音播放
  Services/LiveKitVoiceService.cs  连接、发布、订阅、静音门控
  Config/AppConfig.cs        vtr.cfg 读写
  UI/Theme.cs, UI/Log.cs     深色主题、日志
  third_party/openvr_api.cs  Valve 官方绑定（已加 FromInterface）
runtime/win64/openvr_api.dll OpenVR 运行时（随 exe 分发）
tools/gen_token.py           签发测试 Token
dist/                        发布产物
```

## 构建（Linux 交叉编译，产物是 Windows exe）

```bash
/root/.dotnet/dotnet publish src/VTR.PoC/VTR.PoC.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=false -o dist/folder
```

单文件：

```bash
/root/.dotnet/dotnet publish src/VTR.PoC/VTR.PoC.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -o dist/single
```

Windows 上直接 `dotnet publish` 或 `build.cmd` 同理。

## 运行要求（最容易踩的坑）

1. **活动 OpenXR 运行时必须是 SteamVR**。VDXR（Virtual Desktop）或 Oculus 运行时下，
   VRChat 根本不经过 SteamVR，OpenVR 永远读不到位姿，表现就是 121。
   查 `HKLM\SOFTWARE\Khronos\OpenXR\1\ActiveRuntime` → 应为 `...\SteamVR\steamxr_win64.json`。
2. **SteamVR 提权了，VTR 也必须提权**。Steam 以管理员启动时 vrserver 是高完整性，
   中完整性客户端 `OpenProcess` 被拒（日志里是 `拒绝访问 (5)`），同样报 121。
3. VTR 会在界面显示当前运行时；运行时不对时直接给提示，不再静默失败。

## 运行

1. 解压到任意目录（`VTR.PoC.exe` 与 `openvr_api.dll` 必须同目录）。
2. 启动 SteamVR（VRChat 可以先不启动）。
3. 呼号每次启动自动生成（`VTR-XXXX`），不用填；填「房间」「房间口令」点「连接」——**不用再手工贴 Token**。
   客户端会向鉴权服务现取一张 12 小时有效的 token（服务端代码见 `server/`）。
   勾上「启动时自动连接」，以后开软件就自动鉴权进房。

   手工 Token 仍然可用（写进 `vtr.cfg` 的 `token=`），作为鉴权服务不可达时的兜底。
5. 手柄靠近头显 < 20cm 持续 80ms → 发射；离开 > 28cm → 停止。
6. 兜底热键：`Ctrl+Alt+Space` 切换发射（再按一次关闭），用于追踪不可用时。
7. 右侧「频道成员」里 ▲ 表示**当前真的在输出音频**（按音频峰值判定，不是按帧到达），后面跟着电平百分比。
8. 「测试播放」会放 440Hz 并用 WASAPI 回环测输出电平 —— 测到才算真的放出来了。

服务器地址（PoC）：

- 纯 HTTP 信令（当前证书过期，浏览器/客户端走这个）：`ws://211.136.195.100:49031/livekit`
- HTTPS 信令（证书续期后可用）：`wss://liziiptv.site:49030/livekit`

## PTT 实现要点

- 音频轨常驻，**不**在 PTT 时发布/取消发布轨道。
- PTT 关闭时推**等长静音帧**（不是停止推流），避免对端抖动缓冲饿死。
- 采集设备常开，只在设备切换时重启。
- 追踪失效 / 断连 / 退出 → 立即 OFF，且不复用过期坐标。

## 已知问题

见 `KNOWN-ISSUES.md`。
