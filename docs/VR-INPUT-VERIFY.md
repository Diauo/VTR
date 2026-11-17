# VR 输入排查手册（VTR 1.5.5）

三条实测故障的根因与判定方法，全部来自 `Steam\logs\vrclient_VTR.txt` 原始日志，不是推测。

部署位置：`D:\Program\VTR\`

---

## 一条命令看全部

```
cd /d D:\Program\VTR
VTR.exe --vrinputcheck
```

依次打印：清单是否存在 → 提权状态 → 能否打开 vrserver → SteamVR 认成谁 →
控制器 profile → 10 秒实时按键值。

**最该看的是 `myAppKey`：**

```
myAppKey=vtr.rz99.tacticalradio      ← 正常
myAppKey=system.generated.vtr.exe    ← 进程没认领，绑定不生效
```

---

## 故障一：按键完全没反应

两个独立原因，都真实出现过。

### 1a 进程没有认领 app key

日志特征：

```
Not looking for a good app key because Steam didn't start this app
App key after connect message:system.generated.vtr.exe
```

只注册清单不够。运行中的进程必须认领一次 key，否则 SteamVR 不加载它的
`default_bindings`，动作永远收不到值。
修法：`IdentifyApplication(0, AppKey)`——每次启动都要做，这是会话级状态。

### 1b 绑了设备根本不存在的输入

`pico_controller`（Quest 走 Steam Link）的 profile 实际是：

```
/input/trigger   type=trigger   click=None   value=True
/input/grip      type=trigger   click=None   value=True
```

**没有 click 输入。** 把 boolean 动作绑到 `click` 上会被 SteamVR 静默丢弃，不报错。
修法：扳机/握持声明为 `vector1` 并绑 `pull`，用行程阈值判定。
只有 Vive / WMR 的握持真的是 button，这两类保留 `GripLeftPressed/GripRightPressed`。

**判定**：诊断器报 `RESULT 全程没有任何输入值` = 绑定没生效，不是按键坏了。

---

## 故障二：第二次启动初始化失败

日志特征：

```
Unable to open process id=5700 from pipe SteamVR_Namespace
after connecting because 拒绝访问。 (5)
Not starting vrserver for VRApplication_Background application.
```

**不是 SteamVR 卡死，是权限不同级。** SteamVR 以管理员运行时 vrserver 是 High 完整性，
普通权限的 VTR 是 Medium —— Medium 永远打不开 High 进程，重试多少次都一样。

修法：`app.manifest` 声明 `requireAdministrator`，两边同级，双击时弹一次 UAC。

**不要用重启 SteamVR 解决这个**——SteamVR 以管理员启动是用户的选择，有他自己的原因。

---

## 故障三：SteamVR 里看不到 VTR

两个条件都要满足：

1. `myAppKey` 是 `vtr.rz99.tacticalradio`（见 1a）
2. `.vrmanifest` 里有 `image_path`——没有图标，应用库里就是空白项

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
| `namespace` | `可连接` |
| `myAppKey` | `vtr.rz99.tacticalradio` |
| `controllers` | `type=pico_controller` |
| `RESULT` | `收到输入，动作层工作正常` |

---

## 手动补绑（自动绑定没生效时）

```
SteamVR → 设置（齿轮）→ 控制器 → 管理控制器绑定 → 选 VTR Tactical Radio
左手：扳机 → TriggerLeft，握持 → GripLeft
右手：扳机 → TriggerRight，握持 → GripRight
```

只需设一次，之后 SteamVR 会记住。
