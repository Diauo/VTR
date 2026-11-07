> 历史实测证据，保留原路径供诊断工具引用；不是实施规范。当前遵循 [v1.3.1](../design/VTR-Design-v1.3.1.md)。

# 2026-11-03 VTR 再次无法连接：检查结果

检查时间：2026-11-03 21:57–22:13（Asia/Shanghai）。原始证据目录：`runs/incident-20261103-215753/`。

## 已确认的直接故障

**VTR 正在走 SteamVR/OpenVR，但 SteamVR 的共享命名空间入口不能接受新连接。** 当前表现发生在初始化/连接阶段，尚未进入设备识别和位姿采样。用户界面若称“无法识别运行时”，会把故障阶段混淆。

- Windows 32/64 位默认 OpenXR 项均为 SteamVR。更直接的证据是最新 `vrclient_VTR.PoC.txt`：实际加载 SteamVR runtime，`vrclient type=VRApplication_Background`，随后 `WaitNamedPipe SteamVR_Namespace ... (121)`，再返回 OpenVR 的后台应用初始化错误。
- `WaitNamedPipeW` 只读检查：`SteamVR_Namespace` 超时（Windows ERROR_SEM_TIMEOUT=121）；同一次检查 `VR_ServerPipe_5688` 可用。检查没有向它发送原始协议数据。
- Microsoft Handle 找到当前 vrserver PID 5688 对该管道的服务端句柄 `0x134c`；只有 vrserver 持有同名管道句柄。
- 复制句柄后只读查询 `FilePipeLocalInformation`：NTSTATUS=0，CurrentInstances=1、NamedPipeEnd=1、NamedPipeState=4（CLOSING）、ReadDataAvailable=4。没有关闭或操作原始句柄，没有消费剩余数据。
- 当前 VTR 0.3 PID 29828 与 vrserver 均为管理员权限、Session 1、非 AppContainer，故当前不能仅用“未以管理员运行”解释。
- 0.3 和 0.4 目录内 `openvr_api.dll` 的 SHA-256 相同：`bab8ac6ef64e68a9ca53315b0014d131088584b2efdfa6db511d67ec03cfcb4a`。这是此前取自 Valve 官方 SDK 的同一文件散列，未发现两版加载器文件不同。

管道状态定义：[Microsoft FILE_PIPE_LOCAL_INFORMATION](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ns-ntifs-_file_pipe_local_information)。状态 4 是正在关闭，状态 2 才是监听。

## 解释“刚才正常，旧版重开也不行”的时间线

| 时间 | 观测 |
|---|---|
| 21:16:53 | VTR 日志记录 OpenVR Background 已就绪，IVRSystem_026 |
| 21:48–21:57 | 0.3 日志持续出现 PTT ON/OFF，最后一组为 21:57:15.103 / 21:57:15.873 |
| 21:57:26.026 | SteamVR 记录原 VTR PID 35680 断开并退出 |
| 21:57:39–21:57:42 | 新 VTR PID 23420 初始化，命名空间超时 |
| 22:05–22:07 及检查期间 | 0.3 PID 29828 每约 8 秒重新尝试初始化，持续相同超时 |

由此支持的解释：此前已建立的 VTR 会话还能继续使用，重开 VTR 时必须重新经过 namespace 握手，却被当前入口状态阻挡。旧版也无法重新连接与此吻合。**不能据此认定 0.4 无 bug，但这不是只有 0.4 才出现的连接故障。** 本轮尚未恢复连接或验证位姿。

前一轮 21:21 的独立探针日志还显示：普通权限探针连接 namespace 后遭遇对 vrserver 的进程访问拒绝（Windows 5），提升权限的独立探针随后停在连接阶段。这说明不能把所有 OpenVR 121 都归为一个原因；也不能把这次故障直接归咎于 VDXR。现有日志未证明最早是谁、什么操作使 namespace 停在 CLOSING。

## 深层诱因仍未确定

本轮对 vrserver 的 56 个线程进行了 Windows Wait Chain Traversal 只读查询，没有检测到等待环或可解析的跨线程等待链。WCT 对不支持的等待对象可能只返回单个线程节点，因此**没有检出死锁不等于证明无死锁**。没有暂停线程、抓取完整调用栈或附加调试器，尚不能指出造成状态残留的具体代码、驱动或软件。

说明：[Microsoft GetThreadWaitChain](https://learn.microsoft.com/en-us/windows/win32/api/wct/nf-wct-getthreadwaitchain)。

本轮未重新运行 OpenVR 初始化探针，避免增加新的初始化请求；没有重启 SteamVR/VRChat、没有切换默认 runtime、没有修改 VTR 或 SteamVR 配置。检查前后 Steam/vrserver/vrmonitor/vrcompositor PID 未变化。

## 当前处理与给 Hermes 的修正

1. 正在游戏时保留现场。反复切回 SteamVR、反复更换 VTR 版本或提升权限没有证据能修复此 namespace 状态，不应作为自动恢复动作。
2. 用户结束游戏后，可以自行重启 SteamVR，再启动一个 VTR，验证新建连接是否恢复。这是下一步恢复对照，**本轮未执行，不保证必然解决**。恢复后还应重复“退出 VTR → 再启动”，检查复现性。
3. VTR 应把 `RuntimeDetected`、`ClientConnected`、`TrackingValid` 分开显示。该事件应报告“SteamVR 已找到，namespace 连接超时”，同时显示实际 OpenVR 符号码/Windows 日志错误，而非笼统“无法识别运行时”。
4. 原生初始化放 helper，设定外部 watchdog；启动和销毁串行化，失败后有上限退避。不要让 UI 取消标记误以为已中止 P/Invoke，也不要允许旧初始化还在阻塞时再开同进程初始化。
5. 权限匹配是另一个需要修复的边界（前轮确有 Windows 5），但永久管理员不能替代 namespace 故障处理。本轮当前失败的 0.3 与 SteamVR 已同为管理员。
6. 多运行时任务书继续实施，但验收增加：同一 SteamVR 会话内 VTR 反复冷启动/退出、普通权限访问失败后的恢复、helper 初始化超时后的恢复、已连接 VTR 可用而新连接失败的场景。不能只测一次首次连接。

## 证据文件

- `state.json` / `final-state.json`：注册默认项、进程权限/PID、DLL 散列、检查前后 PID 对照。
- `pipe-detail.json` / `pipe-handles.txt`：管道归属及状态。
- `vrclient_VTR.PoC.txt` / `vrclient_VTR.PoC.txt-timeline.txt`：最新初始化失败。
- `vrserver.txt` / `vrserver.txt-timeline.txt`：旧连接退出及持续运行的服务端。
- `VTR-PoC-0.3-win-x64-last65.txt`：旧版此前 PTT 活动。
- `wait-chains.json` / `worker-complete.txt`：WCT 原始结果及完成标记。

VTR 目录可能包含随发布包复制的历史日志；本文对关键退出/新启动的归因主要使用 SteamVR 按 PID 记录的客户端/服务端日志，避免仅用目录名归因。
