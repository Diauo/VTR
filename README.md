# VTR · 虚拟战术无线电（PoC 0.1）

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

## 运行

1. 解压到任意目录（`VTR.PoC.exe` 与 `openvr_api.dll` 必须同目录）。
2. 启动 SteamVR（VRChat 可以先不启动）。
3. 生成 Token：

```bash
python3 tools/gen_token.py --room vtr-poc --identity alice
```

4. 把服务器地址、Token 填进界面，点「连接」。
5. 手柄靠近头显 < 20cm 持续 80ms → 发射；离开 > 28cm → 停止。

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
