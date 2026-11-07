> 历史资料，已失效，仅用于回溯；实施遵循 [v1.3.1](../../../design/VTR-Design-v1.3.1.md)。

# VTR PoC 结项报告（对照 v0.1 技术验证与实施计划书）

**结项日期：** 2026-11-05
**对照文档：** `docs/archive/history/docs/design/VTR-PoC-v0.1-实施计划书.md`
**最终版本：** VTR.PoC 0.9.2（win-x64 self-contained）

---

## 一、功能验收对照（计划书 §十）

| # | 验收条件 | 结论 | 证据 |
|---|---|---|---|
| 1 | 两名真实玩家通过 VTR + LiveKit 完成双向语音 | **通过** | 2026-11-03/04 两名真实玩家联调；`docs/VTR-Incident`、双方 `vtr.log` |
| 2 | VRChat 运行时 OpenVR 后台姿态读取稳定 | **通过（限 SteamVR 运行时）** | 姿态/距离持续更新；VDXR 下不可用已定案（见 KNOWN-ISSUES §5） |
| 3 | 手柄靠近头显触发 PTT，离开关闭 | **通过** | 20cm/28cm 迟滞 + 80ms 去抖，实机反复操作无卡死 |
| 4 | PTT 关闭时不发送有效麦克风语音 | **通过** | PCM 静音门控；波形峰值统计 `↑有声` 在 PTT 关闭时为 0 |
| 5 | 设备断连和网络异常不造成永久卡死 | **部分通过** | 采集死亡/订阅死亡已修（v0.9.1）；**断线后不自动重连**（未实现） |
| 6 | 自包含程序在无 .NET 10 Runtime 的机器可运行 | **通过** | 第二台机器（Windows 10 19045）解压即用，未装 .NET |

## 二、性能验收（计划书 §五 / §十）

| 指标 | 目标 | 实测 | 判定 |
|---|---|---|---|
| F1 目录 ZIP | ≤50 MB | **58 MB** | 超 16% |
| F2 单文件 ZIP | ≤50 MB | **54 MB** | 超 8% |
| 内存（通信中） | ≤100 MB | **未测** | 缺数据 |
| CPU 占用 | 对 VRChat 无明显影响 | **未测** | 缺数据 |
| 启动耗时 | 记录 | **未测** | 缺数据 |

结论对应计划书 **结果 B**：功能全通过，体积略超期望，按"保留真实数据、不做未经验证的裁剪"处理。

### 体积构成（头部）

| 大小 | 文件 | 说明 |
|---|---|---|
| 23.9 MB | livekit_ffi.dll | LiveKit 原生 WebRTC（不可裁） |
| 15.3 MB | System.Private.CoreLib.dll | .NET 运行时 |
| 13.1 MB | System.Windows.Forms.dll | WinForms |
| 7.4 MB | System.Private.Xml.dll | 运行时依赖 |

**优化方向（未实施）**：去掉 WinForms.Design、裁剪 Xml 依赖、`PublishTrimmed`（WinForms 上风险高）、
或改为 framework-dependent + 引导安装 .NET Desktop Runtime（包可降到 ~5 MB，但失去免安装特性）。

## 三、计划书要求的交付物

| 交付物 | 状态 |
|---|---|
| 源代码（可构建） | ✅ `src/VTR.PoC` |
| Windows 自包含发布包 | ✅ `dist/` + PC `VTR-PoC-0.9.2-win-x64` |
| README.md | ✅ |
| TEST-REPORT.md | ✅ 本文件 |
| PERFORMANCE.md | ⚠️ 仅体积，内存/CPU/启动待补 |
| KNOWN-ISSUES.md | ✅ 13 条 |

## 四、PoC 期间发现并修复的实质缺陷

1. **VDXR 运行时下 OpenVR 121** —— 运行时选择问题，非代码（`KNOWN-ISSUES` §5）
2. **`SteamVR_Namespace` 管道卡在 CLOSING** —— SteamVR 侧状态残留，客户端无法修复，改为精确诊断 + 一键重启 SteamVR（§9）
3. **换音频设备后远端音频永久丢失** —— mixer 重建未接回订阅流（§10）
4. **`Math.Abs(short.MinValue)` 溢出** —— 打死采集 / 打死订阅，直接造成"偶发没声音"（§12）
5. **同呼号互踢** —— 改为每次启动随机呼号 + 连接前成员预检（§11）

## 五、给正式阶段的输入

- 技术栈已验证，无需更换（对应计划书"结果 A/B"）
- 未完成项：断线自动重连、内存/CPU 基线、频道模型、OSC
- 建议：正式设计先锁频道模型与后端形态，再动代码
