> 历史资料，已失效，仅用于回溯；实施遵循 [v1.3.1](../../design/VTR-Design-v1.3.1.md)。

# 包体积与构建记录（PoC 0.1）

构建环境：Linux（ALPHA），.NET SDK 10.0.403，交叉编译 `win-x64` self-contained。
**注意：以下只有体积数据；内存/CPU/启动耗时必须在 Windows 实机测量，尚未进行。**

## 发布命令

```bash
# F1 目录发布
dotnet publish src/VTR.PoC/VTR.PoC.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=false -o dist/folder

# F2 单文件发布
dotnet publish src/VTR.PoC/VTR.PoC.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -o dist/single
```

## 实测体积

| 指标 | 目标 | 实测 |
|---|---|---|
| F1 目录总大小 | 实测 | **138 MB** |
| F1 ZIP | ≤50 MB | **58 MB** |
| F2 单文件 exe | 实测 | **131 MB**（+ openvr_api.dll 818 KB） |
| F2 ZIP | ≤50 MB | **54 MB** |
| 交付包（F1 + 文档） | — | 58 MB |

两项 ZIP 都超出 50 MB 期望值约 8~16%，未做裁剪（按任务书要求保留真实数据）。

## 前十大文件（F1）

| 大小 | 文件 |
|---|---|
| 23.9 MB | livekit_ffi.dll（LiveKit 原生 WebRTC） |
| 15.3 MB | System.Private.CoreLib.dll |
| 13.1 MB | System.Windows.Forms.dll |
| 7.4 MB | System.Private.Xml.dll |
| 5.8 MB | System.Windows.Forms.Design.dll |
| 4.4 MB | coreclr.dll |
| 3.5 MB | System.Linq.Expressions.dll |
| 3.5 MB | System.Windows.Forms.Primitives.dll |
| 2.6 MB | System.Data.Common.dll |
| 2.4 MB | System.Security.Cryptography.dll |

## 体积构成判断

- 自包含 .NET 10 桌面运行时 ≈ **80 MB**（不可压缩的硬成本，除非改用框架依赖发布）。
- LiveKit 原生库 ≈ **24 MB**（libwebrtc 打包进去的必然结果）。
- 自己的代码 + NAudio + OpenVR ≈ 1 MB 量级。

结论：50 MB 目标在「自包含 + WinForms + libwebrtc」这个组合下**结构性达不到**。
真要压到 50 MB 以下，只有两条路（PoC 阶段都不建议动）：
1. 框架依赖发布（要求目标机装 .NET 10 Desktop Runtime）→ 可降到 ~30 MB；
2. 换 Rust/Tauri（无 .NET 运行时）→ 但会推翻已验证的技术栈。

## 待测（实机）

- [ ] 首次启动耗时 / 二次启动耗时
- [ ] S1–S6 六种场景的工作集、私有字节、CPU 平均与峰值
- [ ] 30 分钟持续通话 + 反复 PTT 后的内存变化
- [ ] 断连/恢复后的资源残留
- [ ] 无 .NET 10 Runtime 的机器上开箱即用
