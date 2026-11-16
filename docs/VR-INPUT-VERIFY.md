# VR 按键修复 · 实机验证步骤

版本：VTR 1.5.4 + vr-input 分支（commit `369180c`）
部署位置：`D:\Program\VTR-vrinput2\`

---

## 先说明这一版改了什么

两个独立问题，分开处理：

| 问题 | 原因 | 修法 |
|---|---|---|
| 手柄按键读不到 | 走的是 OpenVR 已废弃的 legacy 按钮位掩码；你的 Quest 3 走 `pico_controller` profile，它的 grip 是 trigger 类型（只有行程、没有 click 位） | 改用 SteamVR 动作层（IVRInput），照 OVR Advanced Settings 的做法 |
| 偶尔 121 / 拿不到管道 | SteamVR 以管理员身份运行，而 VTR 是普通权限，`OpenProcess(vrserver)` 被拒 | VTR 提供「以管理员重启 VTR」按钮，**不动 SteamVR** |

注册成 SteamVR 正式应用（`vtr.rz99.tacticalradio`）后，按键绑定才有归属，
可以在 SteamVR 的绑定界面里给 VTR 单独改键，不和 VRChat 抢同一套。

---

## 验证步骤（三步，约三分钟）

### 第一步：诊断器（不开 VTR 主界面）

在桌面会话里双击命令行跑（**不要经 SSH**，SSH 会话读不到 VR）：

```
Win+R  →  cmd  →  回车
cd /d D:\Program\VTR-vrinput2
VTR.exe --vrinputcheck
```

期望看到：

```
INPUTCHECK actionManifest=...\data\vr\action_manifest.json exists=True
INPUTCHECK appManifest=...\data\vr\vtr.vrmanifest exists=True
INPUTCHECK steamvrRunning=True namespace=可连接
INPUTCHECK registered=已注册为 SteamVR 应用
INPUTCHECK appInstalled=True key=vtr.rz99.tacticalradio
INPUTCHECK controllers left=idx=N type=pico_controller right=idx=M type=pico_controller
INPUTCHECK actions=ready
按住扳机/握持，观察下面的位是否变化（Ctrl+C 退出）：
  L T0 G0 v=0.00   R T0 G0 v=0.00
```

**这时按住扳机或握持**，字母应变成 `T1` / `G1`，`v=` 数值应跟着变化。

### 第二步：如果位不变

说明该手柄的默认绑定没绑上。到 SteamVR 里指定一次（只需一次，之后会记住）：

```
SteamVR → 设置（齿轮）→ 控制器 → 管理控制器绑定
→ 找到 "VTR Tactical Radio"
→ 给左手/右手分别指定：扳机 → TriggerLeft/TriggerRight，握持 → GripLeft/GripRight
```

设完再跑一次 `--vrinputcheck` 确认位会变。

### 第三步：主程序

```
D:\Program\VTR-vrinput2\VTR.exe
```

进 VR 页，底部那行会显示 **按键：动作层**。

- 若显示 **按键：legacy** → 动作层没建起来，把 `--vrinputcheck` 的输出发给 99
- 若提示「SteamVR 以管理员身份运行，VTR 权限不足」，页面上会出现 **「以管理员重启 VTR」** 按钮，点它，UAC 确认即可。**不会重启或关闭 SteamVR。**

---

## 需要回传给 99 的信息

任一步不符合预期，把这几个发过来就够定位：

1. `VTR.exe --vrinputcheck` 的完整输出
2. VR 页底部那两行（`按键：…` 和 `→ …`）
3. 若是 121/124，`C:\Program Files (x86)\Steam\logs\vrclient_VTR.exe.txt` 里最后 20 行

---

## 99 自己已经验过的部分（不占用你时间）

```
dotnet build                         0 error 0 warning
dotnet publish (单文件)               data\vr\ 正确落在 exe 旁，5 套绑定 + 清单齐全
绑定自洽校验                          每个 binding 引用的动作都在 manifest 声明，无遗漏
tools/AudioWiringCheck               PASS 60
tools/ClientStateCheck               PASS 41
tools/UiLayoutCheck                  PASS 151805 (failures=0)
--render vr 页 1680x1140@1.5         内容纵向 8→1126，底部留白 14 行，无溢出/裁切
```

**没验的：** 动作层在真实 SteamVR 上能否建立、`pico_controller` 绑定是否被接受、
按键位是否真的跳动 —— 这些必须有头显才能证明，99 的构建机没有 VR 环境。
