> 历史实测证据，保留原路径供诊断工具引用；不是实施规范。当前遵循 [v1.3.1](../design/VTR-Design-v1.3.1.md)。

# VTR 多运行时兼容方案 · 给 Hermes

日期：2026-11-03（Asia/Shanghai）。目标：保留后台语音软件形态，在用户运行游戏时读取头显/手柄，按靠近头显触发 PTT。本文是环境审计和实现方案，不是已完成的多后端实现。

## 1. 结论与此前诊断的修正

用户提供了新的对照结果：此前使用 VDXR，改用 SteamVR 运行时后 VTR 正常。VTR 发布目录文档显示当前 VR 接入采用官方 OpenVR C# 绑定。VDXR 是独立 OpenXR runtime，可以绕过 SteamVR；OpenVR 客户端不能自动从它取得追踪数据。[VDXR 官方说明](https://github.com/mbucchia/VirtualDesktop-OpenXR/wiki)

因此兼容工作的优先项是**按实际追踪能力选择后端**，不能把 OpenVR 初始化失败一概显示成“请启动 SteamVR”或“请以管理员运行”。10 月 31 日的管道 CLOSING 是当时真实观察，无法证明由 VDXR 导致，也不足以单独解释用户的软件问题。该历史观测保留，根因归属需要修正为尚未证实。

建议首批正式支持两条路径：

| 使用场景 | 首选接入 | 达到正式支持的条件 |
|---|---|---|
| 游戏实际经 SteamVR，含 VD → SteamVR、PICO → SteamVR | `SteamVrOpenVrProvider`，Background=3 | 同时取得头显/双手，后台不失效，游戏焦点和帧率不受影响 |
| VD + VDXR 直连游戏 | `OpenXrHeadlessProvider`，启用 `XR_MND_headless` | 枚举扩展、无图形会话、与游戏并行、双手有效且不抢焦点全部通过 |
| Meta Quest Link/Air Link 原生 Oculus runtime | 先探测 headless 能力；不足则标记姿态功能未支持 | 不根据“安装了 Oculus”宣称可用；后续可独立研究 LibOVR Invisible 后端 |
| PICO Connect | 本机未发现独立注册的 PICO OpenXR manifest | 当前只承诺其实际接入 SteamVR 的路径；将来按能力纳入 |
| 不具备后台位姿能力、设备未连接、权限/服务异常 | 全局热键或 UI PTT，显示具体原因 | 语音仍可工作，姿态门控保持 OFF，不自动改默认运行时 |

## 2. 本机环境：已经检查到的事实

原始证据：`runtime-audit-2026-11-03/environment.json`、`vdxr-extensions.json`。

- HKLM 64 位 `SOFTWARE\Khronos\OpenXR\1\ActiveRuntime` 为 `C:\Program Files (x86)\Steam\steamapps\common\SteamVR\steamxr_win64.json`；32 位对应 `steamxr_win32.json`。这是新实例的默认选择，不能单凭它判断已经运行的游戏使用什么。
- AvailableRuntimes 同时有 SteamVR、`C:\Program Files\Virtual Desktop Streamer\OpenXR\virtualdesktop-openxr.json`、`C:\Program Files\Oculus\Support\oculus-runtime\oculus_openxr_64.json`，对应 32 位项也存在；值为 0 不等于这三套同时活跃。
- Virtual Desktop Streamer 文件版本 `1.34.25.0`。VDXR DLL 文件版本 `1.1.0.0`；本机协商返回的 OpenXR API 版本为 `1.1.62`。文件版本/API 版本不是同一个概念。
- 从本机已安装的 VDXR DLL，通过官方 loader/runtime negotiation ABI，仅调用扩展枚举，确认暴露 `XR_MND_headless:3`、`XR_KHR_win32_convert_performance_counter_time:1` 等共 33 项扩展。**未创建 instance/system/session，未验证并行位姿读取。** `enumerate_vdxr.py` 仅为诊断，生产后端用官方 Khronos loader，不复制这个直连 DLL 的办法。
- 64 位隐式层注册了 `XR_APILAYER_VIRTUALDESKTOP_oculus_compatibility`。注册存在并不代表每个应用都会启用或受它影响；正常情况下不要全局禁用它。
- OpenVR 路径注册指向上述 SteamVR，external_drivers 当前仅含 Virtual Desktop 的 `OpenVRDriver`。PICO Connect 文件仍在 `D:\Program\PICO Connect`，不能把“文件存在”当成当前已启用驱动。
- 审计时 SteamVR 三进程、OVRServer_x64、VirtualDesktop.Service 和 `D:\Program\VTR-PoC-0.3-win-x64\VTR.PoC.exe` 存在。VTR 和 SteamVR 都是提升权限的 Session 1 进程。OVRServer 存在不证明游戏正在用 Meta runtime；VD Service 在 Session 0 也不说明用户会话位姿可用。
- 当前诊断进程没有 XR_/VR_/OPENXR/OPENVR 环境覆盖。未读取 VTR 进程自身环境，因此不能据此排除其单独覆盖。
- VTR 随附 README 描述 C#/.NET 10 WinForms、OpenVR 官方 C# 绑定、LiveKit 与 NAudio，以及独立 `VrInputService`/`PttController`。README 标注 PoC 0.1，目录标注 0.3，实际源码版本请 Hermes 在自己的仓库核对，不依据文件名猜测。

此次附加 OpenVR 独立复测：普通权限仍返回 OpenVR 121；提升权限的探针停在 VR_Init，未在预期时间完成，已只终止我们自己的探针进程。**不能把用户报告的 VTR 恢复正常写成独立探针也已成功。** 结果位于 `runs/20261103-steamvr*`。本轮没有切换运行时、重启/关闭 VR 软件、附加调试器或改写 VTR 文件。

## 3. 必须区分的四层

1. 游戏使用的 API：OpenVR / OpenXR / LibOVR。
2. 运行时：SteamVR / VDXR / Meta 等。
3. 传输与驱动：Virtual Desktop、Quest Link、PICO Connect 等。
4. VTR 的追踪后端。

注册表默认项只是线索。游戏可能已经加载旧 runtime，也可能有进程级 `XR_RUNTIME_JSON` 或启动器覆盖；VD 的 Automatic 也可能按游戏选择路径。进程名、安装清单和注册表都不能代替新鲜、有效的位姿样本。[OpenXR loader runtime 选择说明](https://registry.khronos.org/OpenXR/specs/1.1/loader.html)

不要让 VTR 自动启动另一套渲染运行时或修改系统 ActiveRuntime 来“修复”。显式选择后端应可保存为用户偏好；Auto 必须输出实际选择及原因。

## 4. C# 结构和进程隔离

在 `VrInputService` 下拆成 RuntimeDiscovery、ProviderSupervisor、两个 Provider；现有 PttController 与音频/LiveKit 发布逻辑独立保留。推荐 Native VR 调用放在 x64 helper 进程，WinForms 主进程仅消费追踪帧。Native 初始化可能阻塞，CancellationToken 无法中止阻塞的 P/Invoke，需父进程超时回收自己的 helper，不能杀 vrserver。

示意契约（须按实际仓库类型改名）：

```csharp
enum TrackingStatus { Starting, Ready, Disconnected, Unsupported,
    PermissionDenied, RuntimeUnavailable, TrackingLost, TimedOut }

record HandPose(Vector3 PositionInHeadMeters, bool PositionValid,
    bool PositionTracked, bool ActionActive);
record TrackingFrame(long Sequence, long ReceivedQpc, string Epoch,
    string Provider, string RuntimeName, HandPose Left, HandPose Right);

interface ITrackingProvider : IAsyncDisposable {
    Task StartAsync(TrackingOptions options, CancellationToken ct);
    IAsyncEnumerable<TrackingFrame> ReadFramesAsync(CancellationToken ct);
}
```

真实契约还要携带每只手的 sampleTime、positionSource（OpenVR 设备原点/OpenXR grip/手部关节）、故障码和追踪质量。单手丢失只清除该手；两手都不可用、头显无效、数据超时、后端切换则立即 OFF。不要把身份不明的 controller 索引直接当成左/右。

IPC 优先使用限当前用户的命名管道，不开公网端口。host 与 helper 尽量同一用户/权限等级；先保证普通用户可正常使用，提升权限只作为诊断条件。每个 helper 独立加载自己的 native 依赖，避免 OpenVR/OpenXR 函数和不同 ABI 混在 UI 中。

默认 OpenXR helper 遵循 loader 选择。用户明确指定 VDXR 等 runtime 时，可以仅在新 helper 的 `ProcessStartInfo.Environment["XR_RUNTIME_JSON"]` 设置其可信 manifest 的绝对路径（UseShellExecute=false），不改主进程环境或注册表；不要为了兼容而全局替换 loader/DLL。检查位数、manifest 和 library_path 均有效，并记录实际加载 runtime。一个 helper 加载 runtime 后不原地改环境来切换，必须退出重建；进程 override 的效果同样需要实际检测确认。

## 5. SteamVR 后端

保留 `VR_Init(..., VRApplication_Background)`，不退回 Scene 类型。30–60 Hz 的 `GetDeviceToAbsoluteTrackingPose(Standing, 0, poses, 64)` 足够作为起点。使用 class+role 识别头显/左右手。保持同一时刻、同一坐标系，然后计算：

`handInHead = transpose(R_head) * (p_hand - p_head)`

这样 Provider 输出统一的头部局部坐标，PTT 无需了解站立/坐姿空间。保留 `bDeviceIsConnected`、`bPoseIsValid`、TrackingResult，并拒绝超时/非有限数据。默认读取原点与 OpenXR grip 原点可能不一致，必须记录来源并按设备校准，不能宣称相同 20 cm 阈值在两个后端上物理含义完全相同。[Valve 位姿 API](https://github.com/ValveSoftware/openvr/wiki/IVRSystem::GetDeviceToAbsoluteTrackingPose)

## 6. VDXR：OpenXR Headless 后端

不是创建隐藏窗口渲染，也不是把 core OpenXR session 当成后台客户端。先枚举 `XR_MND_headless`，只有存在才进入本路径。扩展明确允许无图形绑定创建会话，无需提交画面或调用 frame loop。[扩展规范](https://raw.githubusercontent.com/KhronosGroup/OpenXR-Docs/main/specification/sources/chapters/extensions/mnd/mnd_headless.adoc)

实现顺序：

1. 用 Khronos OpenXR loader，先请求 OpenXR 1.0，按扩展启用能力，不强制要求 1.1。取得实际 runtimeName/runtimeVersion 供日志与 UI 使用。
2. 启用 `XR_MND_headless`、Windows 时间转换扩展；创建 instance、`xrGetSystem(HMD)`。若缺少 headless，返回 Unsupported，禁止尝试普通图形 session 抢占游戏。
3. 创建无 GraphicsBinding 的 session。建立 VIEW reference space、一个 pose action（left/right subaction paths）和左右 action spaces，提交对应 controller profile 的 `/input/grip/pose` 绑定，再 attach action sets。至少覆盖 simple controller、Oculus Touch、适用的 PICO/Valve profiles；只为 runtime 支持的 profile 建议绑定，结合 `xrGetCurrentInteractionProfile` 记录实际映射。
4. 持续 poll events。READY 时 beginSession，STOPPING 时 endSession，LOSS_PENDING/EXITING 时销毁重连。headless 无需 `xrWaitFrame/xrBeginFrame/xrEndFrame`；不能因没有 frame loop 就停止事件处理。
5. 30–60 Hz，`xrSyncActions`，按左右手查询 pose action `isActive`。用同一 XrTime 调用 `xrLocateSpace(leftGripSpace, viewSpace, t)` 与右手版本，直接取得手相对头部坐标。以 `XR_KHR_win32_convert_performance_counter_time` 把 QPC 转成 XrTime，**不能直接把毫秒、QPC 或 Unix 时间强转为 XrTime**。若不支持可靠时间获取，先返回能力不足，不用魔法时间 0。
6. 检查 POSITION_VALID、POSITION_TRACKED；需要方向时再检查 ORIENTATION_VALID/TRACKED。会话状态/Action 不可用时 OFF；普通会话的“非 FOCUSED”不能被解释成有有效输入。记录具体 XrResult，不把所有错误都合并成未安装 SteamVR。
7. 清理顺序依赖对象逆序销毁；只销毁自己的对象。实际与游戏并行的焦点、pose freshness 和稳定性须实测后才宣称兼容。

VDXR 源码固定检查 commit：`6da20fe478e331c05672243fd82a9a1500cd39f5`。`instance.cpp` 在 HAS_INVISIBLE_MODE 条件下发布 headless 扩展；`system.cpp` 用 headless 条件选择 `ovrInit_Invisible`；`session.cpp` 有 headless 状态处理。它为此方案提供实现依据；本机二进制能力枚举进一步证实支持扩展，但公开源码 commit 不保证等于本机 DLL 的构建版本。[源码](https://github.com/mbucchia/VirtualDesktop-OpenXR/tree/6da20fe478e331c05672243fd82a9a1500cd39f5/virtualdesktop-openxr)

不要把源码“一个进程只允许一个 instance/session”的检查误读成“整个电脑只能一个 session”。跨进程并行是否成功，需要 VDXR+真实游戏验收。

## 7. Auto 选择、故障与切换

```text
用户明确指定后端 -> 验证该后端；失败解释原因，避免静默换源
Auto -> 采集默认项、进程级覆盖、进程/驱动线索
     -> 若显式 VDXR 选择且有 headless：优先 OpenXR Headless
     -> 若 SteamVR 路径可信：优先 OpenVR Background
     -> 若线索冲突：试运行候选 helper，验证新鲜有效头部/手部样本
     -> 不足以确定物理追踪来源：显示选择项，保留手动选择
```

仅“SteamVR 在运行”不能成为抢先选它的理由；即使存在位姿，仍须避免选到无关设备/旧驱动产生的数据。每次只激活一个 PTT 数据源，不混合两套 provider 的头/手/原点。不要同时并发初始化多套真实会话来争抢设备。失败用 1/2/4/8 秒上限退避并带抖动，原生初始化超时例如 10–15 秒；helper 无响应或心跳消失立即 OFF。

监听注册表变化与设备状态，建立新的 epoch；**默认项变化不证明已运行游戏同步切换**。先静音、清空 gate/dwell 和旧样本，重建自己的 helper，再恢复。用户要求可以手动“重新检测”；不强行重启游戏。

UI 示例：`追踪：VDXR / OpenXR Headless · 双手有效`；`VDXR 存在，但缺少后台追踪扩展，改用手动 PTT`；`SteamVR 连接超时：默认 OpenXR 为 VDXR，可尝试 VDXR 后端`。把“运行时已安装”“连接成功”“位姿可用”“后台并行验证通过”作为不同状态。

## 8. PTT 与校准

使用 `distance = length(handInHead - mouthOffsetInHead)`；设备原点、grip 原点和真实嘴部有偏移，提供左右手独立校准。初始保持 VTR 文档的 enter=0.20m、leave=0.28m、dwell=80ms 以减少行为变化，之后让用户调节。保留静音帧/常驻轨道策略，不把运行时切换绑定为 LiveKit 重连。

追踪样本主机接收年龄例如 >150ms 即 OFF，并结合原始样本时间和 tracked 标志识别重复旧样本；150ms 是待实测的保守起点。重定位、原点/设备更换、epoch 切换都清空去抖。仅有旋转或位置推断失败不保持上次发射。任何异常或 helper 被杀，音频门控仍由主进程 watchdog 关闭。

## 9. Hermes 的执行阶段与验收

1. 先增加诊断 UI、后端接口及进程 watchdog，保留 OpenVR 行为；实现一键导出去敏日志（排除 Token/服务器认证数据）。
2. 实现 `OpenXrHeadlessProvider` 独立 helper。先无游戏验证双手、距离和追踪丢失，再在用户方便时启动 VDXR 游戏并行测试。
3. 再完善 Auto、重连、手动热键退路与设备校准。Meta/Oculus 原生运行时进入第二批能力验证，缺能力时明确不支持。

| 验收组合 | 必须检查 |
|---|---|
| SteamVR/OpenVR 游戏 + VTR | 30 分钟双手位姿、靠近/远离触发、游戏焦点不变 |
| SteamVR/OpenXR 游戏 + VTR OpenVR | 游戏走 OpenXR 时后台 OpenVR 同样有效 |
| VDXR/OpenXR 游戏 + VTR Headless | 游戏先启动/后启动均正常，无画面抢占，无依赖 SteamVR |
| VDXR + 无关 SteamVR 已开启 | 不因进程存在自动选错后端 |
| Meta runtime / 无 headless | 明确能力不足，手动 PTT 能工作，不创建抢占型 session |
| 断线、休眠、手柄关闭、重定位、helper 卡死 | 在设定 watchdog 时间内 OFF，不残留发射 |
| 游戏运行中改默认注册项 | 不把注册项变化当游戏已切换；允许重新检测/手动选择 |
| 全程普通用户/全程管理员/权限不一致 | 分别记录结果，拒绝用永久管理员替代兼容性 |

记录 provider/runtime/profile、左右有效率、姿态年龄、门控转换、CPU 与游戏帧率对照。测试清单是待执行工作，本轮未完成这些硬件验收。

## 10. 交付边界

此次完成：本机 runtime/driver/layer 清单、已安装 VDXR 扩展枚举、VTR 发布文档核对、源码与规范核实、实现路线及验收条件。未修改 VTR、未在 VDXR 下创建实际追踪会话、未验证所有 runtime 并行。请将这些证据与方案交给 Hermes，不把方案描述为兼容功能已发布。
