# VR 输入排查手册（VTR 1.5.6）

四条实测故障的根因与判定方法，全部来自 `Steam\logs\vrserver.txt` 与 `vrclient_VTR.txt`
原始日志，不是推测。

部署位置：`D:\Program\VTR\`

---

## 最重要的一条：看 vrserver.txt，不是 vrclient

`vrclient_VTR.txt` 只记录**你这边**握手到哪一步；绑定到底有没有被应用，
只有 `C:\Program Files (x86)\Steam\logs\vrserver.txt` 说了算。

```
findstr /i "vtr" "...\Steam\logs\vrserver.txt"
```

正常的四行连在一起长这样：

```
[Input]    vtr.rz99.tacticalradio (pico_controller) attempting to load ...pico_controller.json
[Input]    vtr.rz99.tacticalradio (pico_hmd)        attempting to load ...generic_hmd.json
[Workshop] Successfully loaded binding file ... for app 'vtr.rz99.tacticalradio'
[Workshop] Successfully loaded binding file ... for app 'vtr.rz99.tacticalradio'
```

**缺一行就是缺一块。** 尤其 `pico_hmd` 那行——没有它就会变成：

```
[Error] vtr.rz99.tacticalradio (pico_hmd) has no configured binding.
        Input will not be available
```

手柄绑定加载成功也没用，整个应用的输入直接不可用。

---

## 故障一：按键完全没反应

按顺序逐层排除，每层都有各自的日志特征。

### 1a 进程没认领 app key

```
App key after connect message:system.generated.vtr.exe    ← 错
App key after connect message:vtr.rz99.tacticalradio      ← 对
```

修法：注册后调 `IdentifyApplication(0, AppKey)`，每次启动都要做。

### 1b 缺 HMD 绑定（最难发现的一个）

见上。`default_bindings` 里除手柄外必须有 `generic_hmd` 和 `generic`。

### 1c 绑了设备根本不存在的输入

`pico_controller`（Quest 走 Steam Link）的 profile 实际是：

```
/input/trigger   type=trigger   click=None   value=True
/input/grip      type=trigger   click=None   value=True
```

**没有 click 输入。** boolean 绑到 click 上会被 SteamVR 静默丢弃，不报错。
修法：声明 `vector1` 并绑 `pull`，用行程阈值判定。
只有 Vive / WMR 的握持真的是 button，这两类保留 `GripLeftPressed/GripRightPressed`。

### 1d 绑定文件里没写 app_key

文件加载成功，但 SteamVR 认不出它属于谁，同样报 `has no configured binding`
（和 1b 一样的报错，来源不同）。

---

## 故障二：第二次启动初始化失败

```
Unable to open process id=5700 from pipe SteamVR_Namespace
after connecting because 拒绝访问。 (5)
```

**不是卡死，是权限不同级。** SteamVR 管理员时 vrserver 是 High，普通 VTR 是 Medium，
Medium 永远打不开 High 进程。已通过 `requireAdministrator` 修掉（实测 `elevated=True`）。

**不要靠重启 SteamVR 解决**——那是用户自己的选择，有他的原因。

---

## 故障三：SteamVR 里看不到 VTR

**这是设计，不是 bug。** `VRApplication_Background`（类型 3）不会出现在应用库和
绑定界面里。OVR 能看到是因为它以 `VRApplication_Overlay`（类型 2）连接。

Background 换取的是「随游戏后台常驻、不干扰合成器」。要进库就得改 Overlay，
那是产品决策，不是修复。

---

## 故障四：每次启动都重装清单（已修）

```
VTR 已注册但目录不符（D:\Program\VTR → D:\Program\VTR\data\vr），重装清单
```

原来拿 `WorkingDirectory`（exe 目录）和 manifest 目录比较，永远不相等，
于是每次启动都删了重装，连带清掉 SteamVR 为该应用保存的状态。现在只看 app key。

---

## 退出时的已知现象（不是故障）

```
WARN VR 线程 8s 内未完成 Shutdown
```

权限不同级时 `VR_Shutdown` 会阻塞不返回（实测 30 秒以上），没有取消手段。
VTR 给有限等待后放弃，进程退出由 OS 回收句柄。
**该修的是权限，不是把这个超时拖长。**

---

## 自检清单

| 检查项 | 期望值 |
|---|---|
| `elevated` | `True` |
| `vrserverOutOfReach` | `False` |
| `myAppKey` | `vtr.rz99.tacticalradio` |
| `hmdBinding ... exists` | `True` |
| vrserver.txt 里 `has no configured binding` | 0 条 |
| vrserver.txt 里 VTR 的 `[Error]` | 0 条 |

---

## 远程排查的限制

从 SSH / 计划任务跑 `--vrinputcheck` 会得到 **124（Init_Internal）**——
进程不在 SteamVR 的交互式桌面会话里，与提权无关，这是操作系统的会话隔离。

远程只能：
1. 确认清单、绑定、图标是否齐全
2. 确认 `elevated` / `vrserverOutOfReach`
3. 读 `vrserver.txt` 判断绑定有没有被应用

**按键是否真的跳动，只能在桌面里双击运行才看得到。**

---

## 手动补绑（自动绑定被改坏时）

```
SteamVR → 设置（齿轮）→ 控制器 → 管理控制器绑定
```

注意：Background 应用可能不在这个列表里。改绑请直接编辑
`data\vr\bindings\*.json`，改完重启 VTR 即可（SteamVR 会重新加载）。
