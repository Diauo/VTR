# VTR 图标包与系统托盘五态接入指南（给 Antigravity）

## 1. 图标清单与状态映射优先级

所有 `.ico` 均内嵌 `256 / 64 / 48 / 32 / 24 / 16 px` 透明底多分辨率帧（小尺寸已加粗外框以保证 Windows 任务栏清晰度）。

系统托盘 `NotifyIcon.Icon` 请按以下**从高到低优先级**动态切换：

| 优先级 | 文件名 | 触发状态 | 视觉语义 |
|---|---|---|---|
| 1（最高）| `vtr_tray_mute.ico` | `EmergencyMute == true` 或 `SAFE_OFF` 激活或被服务端禁言 | 信号红边框 + 红色斜杠（禁发警戒） |
| 2 | `vtr_tray_offline.ico` | 未登录 / 控制连接断开 / 自动重连中 | 灰蓝低饱和单色（离线态） |
| 3 | `vtr_tray_tx.ico` | 正在发射（按住 PTT 或临时借用频道自动 PTT 激活） | 琥珀黄边框与顶杠（发射中） |
| 4 | `vtr_tray_broadcast.ico` | 已进入独占广播频道（非发射待机态） | 信号紫边框与顶杠（独占广播） |
| 5（默认）| `vtr_app.ico` | 主程序 `<ApplicationIcon>`、窗口左上角图标、已连接正常待机 | 深曜石底 + 电光青 `T` + 琥珀角标 |

*注：`png/vtr_app_512.png` 可直接用于「关于」页大徽标及安装包/文档展示；`svg/` 目录保留原始矢量源码。*

## 2. 补充给 Antigravity 的实装 Prompt

```markdown
请将 `assets/icons/` 下的 VTR 新版图标包接入当前 .NET 10 WinForms 客户端：
1. 将 `vtr_app.ico` 设为主项目 `.csproj` 的 `<ApplicationIcon>` 及主窗口 `Form.Icon`，并在「关于」页面展示 `vtr_app_512.png`。
2. 为客户端接入/更新系统托盘 `NotifyIcon`（预加载 5 个 `.ico` 为静态缓存 `Icon` 实例并统一在退出时 `Dispose`，严禁每次状态变化重复从磁盘加载）：
   - 按优先级切换图标：`紧急静音 / SAFE_OFF / 禁言` (`vtr_tray_mute.ico`) > `离线 / 重连中` (`vtr_tray_offline.ico`) > `正在 PTT 发射 / 临时借用发射` (`vtr_tray_tx.ico`) > `独占广播中` (`vtr_tray_broadcast.ico`) > `已连接待机` (`vtr_app.ico`)。
   - 同步更新 `NotifyIcon.Text` 提示当前发射频道与连接状态（例如 `VTR · TX: NPC调度` 或 `VTR · 紧急静音`）。
   - 支持托盘单击/双击唤起主窗口，右键菜单提供基础快捷项（显示窗口 / 切换紧急静音 / 退出 VTR）。
```
