# 第十一批：VR 输入（四功能映射 + 临时频道 + SteamVR 状态）

前提：`VrInputService` 能读到左右手位姿与按键（已有），`PttController` 三态已接（第九批）。

## 1 数据模型（沿用 v1.3.2，不得加"默认角色"式的多余概念）

```csharp
enum RadioFunc { Transmit, NextChannel, PrevChannel, TempChannel }
sealed class FuncBinding {
    RadioFunc Func;
    HandSide Hand;        // Left / Right，必选、互斥
    bool Trigger;
    bool Grip;
}
sealed class TempBinding {
    string ChannelId;
    string ChannelName;
    HandSide Hand;
    bool Trigger;
    bool Grip;
}
```

- 存 `vtr.cfg`（`InputMapping` 扩展），保存即生效，不需要重启
- `Hand` 未设置 → 该功能不触发，VR 页该行显示红字 `未选择手柄`
- 距离门控固定：进 0.20 m / 出 0.28 m / 去抖 80 ms，不做开关

## 2 判定

```
触发 = 该手靠近头显 AND (Trigger ? 该手扳机按下 : true) AND (Grip ? 该手握持按下 : true)
```

- `Transmit`：触发期间 `PttController` 视为按住；松开即停
- `NextChannel` / `PrevChannel`：**上升沿**触发一次，只在「已加入且可发射」的 voice 频道之间循环
- `TempChannel`：按住期间临时把发射目标切到该频道，松开或离开范围立即切回原频道；
  不改变成员关系，不破坏「唯一发射目标」

## 3 冲突

同一物理组合命中多个功能时：`TempChannel > Transmit > 切换`，并在 VR 页底部调试行显示实际命中的功能名与距离（保留两位小数）。

## 4 界面（布局不改，只填数据）

- 功能表四行：功能名 / 左手圆 / 右手圆 / 扳机 / 握持
- 临时频道表：频道 / 左手 / 右手 / 扳机 / 握持 / 删除；底部 `[＋ 添加临时频道]`（弹出频道选择）
- 顶部一行小字：`所有功能均以手柄靠近头显为激活前提（进入 0.20m / 退出 0.28m）`
- 调试行：`L 0.35m R 0.12m · 命中：发射 · PTT 发射中`
- 未检测到 SteamVR：整页盖一层灰字 `SteamVR 未运行，VR 输入不可用`，其余配置仍可编辑

## 5 SteamVR 生命周期

- 启动时 `VrInputService.Start()`；失败按 `LastError` 分档提示（121 → 先查 VDXR 与提权）
- `NeedsSteamVrRestart` → 提示「请重启 SteamVR 后点重试」
- 失焦（窗口不在前台）时只保留 VR 手势，键鼠 PTT 释放
- SteamVR 退出：不崩，标灰，自动每 5 s 重试

## 6 验收

- 左手靠近头显即发射（未勾任何键）；勾扳机后必须按扳机
- 左右手互斥：选右手后左手无反应
- 前进/后退切频道在已加入的两个 voice 频道间循环，不新加入
- 临时频道 A=左手握持、B=右手握持：左手握持发到 A，右手握持发到 B，松开回原频道
- 断 SteamVR 后界面不崩，重连后恢复
- `--render demo` 18 张不变；publish 0 error
