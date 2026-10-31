# 已知问题 / 风险（PoC 0.1）

按「会不会在实机上咬人」排序。

## 1. LiveKit 信令证书已过期（阻塞 wss，已用 ws 绕过）

- `liziiptv.site` 的 Let's Encrypt 证书 `notAfter = 2026-05-07`，acme.sh 是**手动 DNS-01** 模式
  （`Le_Webroot=dns`，无 DNS API 凭据），所以没有自动续期。
- 影响：任何走 `wss://liziiptv.site:49030/livekit` 的客户端都会 TLS 校验失败；
  旧网页语音这半年在浏览器里也是证书报错状态。
- 绕过：已在 voicelobby 的 nginx 增加纯 HTTP 监听 `49031 → /livekit/`（只代理信令，其余 404），
  并在 frpc 增加 TCP 代理 `vtr-ws`（49031 → 127.0.0.1:49031）对外暴露。
  PoC 默认地址：`ws://211.136.195.100:49031/livekit`（已用真实 SDK 从公网 IP 验证 PASS）。
- 正式修复：在 DNS 服务商加一条 TXT 记录完成 DNS-01 续期，然后把客户端地址换回 wss。
  **需要能改 liziiptv.site DNS 的人操作。**

## 2. LiveKit 社区 SDK 单一维护者

- `Livekit.Rtc.Dotnet` 最新版本就是 **0.1.4**（Apache-2.0，作者 pabloFuente）。
- 定位写的是「.NET server applications」，不是官方客户端 SDK；官方生态里 .NET 标注为 community。
- 版本已锁死 0.1.4。若后续停更或与 LiveKit Server 协议不兼容，退路是官方 C++ SDK 或 Rust SDK
  （Rust 有官方 `livekit/rust-sdks`，Windows 支持）。

## 3. 包体积超出 50MB 期望

- 实测：目录发布 138 MB，ZIP 58 MB；单文件 exe 137 MB，ZIP 54 MB。
- 主要占用：`livekit_ffi.dll` 24 MB、`System.Private.CoreLib` 15 MB、`System.Windows.Forms` 13 MB、
  `System.Private.Xml` 7.4 MB、`System.Windows.Forms.Design` 5.8 MB。
- 按任务书要求，未做裁剪（Trimming / Native AOT 均未启用），保留真实数据。

## 4. PTT 手势的实机不确定性

- 20cm/28cm 阈值是按「手抬到脸前」估的，未在真实头显上校准；GUI 可调。
- 若玩家手臂前伸/持枪姿势时手柄自然靠近头显，可能误触发；需要实机观察后再定迟滞参数。

## 5. OpenVR 报 121（Init_NoServerForBackgroundApp）——实机已定位

**症状**：SteamVR 明明在运行，VTR 仍报 `Init_NoServerForBackgroundApp(121)`。

**根因**（来自 `C:\Program Files (x86)\Steam\logs\vrclient_VTR.PoC.txt`）：

```
Client (SteamVR_Namespace) app container state: 1
Unable to open process id=7360 from pipe SteamVR_Namespace after connecting because 拒绝访问 (5)
Not starting vrserver for VRApplication_Background application.
```

vrclient 通过命名管道拿到 vrserver 的 PID，再 `OpenProcess` 打开它做校验；
**打开被拒（错误 5）**时，它就认为服务器没起，于是返回 121。

拒绝的原因是完整性级别不匹配：Steam/SteamVR 以**管理员**身份启动（vrserver 高完整性），
VTR 双击启动（UAC 开启 → 中完整性），中完整性进程无法打开高完整性进程。

**验证**：右键 VTR.PoC.exe →「以管理员身份运行」，应能正常初始化。
**根治**：让 Steam 以普通权限运行（右键 steam.exe → 属性 → 兼容性 → 取消「以管理员身份运行」），
之后 VTR 就不需要提权。

**代码已处理**：v0.2 起会检测这种情况，界面显示「SteamVR 权限不足」并给出「以管理员身份重启」按钮；
同时不再在 SteamVR 启动过程中反复调用 VR_Init（每次调用内部会 WaitNamedPipe 1 秒，会拖慢 SteamVR 启动）。

## 6. OpenVR 后台应用的前提

- `VRApplication_Background` 能拿姿态的前提是 **SteamVR 在跑**，且通常需要有一个 scene app
  （VRChat）在提供 pose 更新。
- 如果 VRChat 走 OpenXR 直连（Virtual Desktop / ALVR / Quest Link），可能没有 SteamVR，
  此时界面会显示「未检测到头显」——这是预期行为，不是 bug。

## 7. 手柄按键读取（附加实验）

- 走的是 legacy `GetControllerStateWithPose`，在 SteamVR Input action 体系下部分设备/绑定可能返回空。
- 结论待实机记录；失败不影响空间手势主流程。

## 8. 未验证项（截至构建时）

- 全部 Windows 运行时行为（音频设备、OpenVR、UI）均未实机验证 —— 构建机是 Linux，只做了交叉编译。
- 双人真实通话、延迟数据、内存占用、CPU 占用全部待测。
