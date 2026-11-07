> 历史资料，已失效，仅用于回溯；实施遵循 [v1.3.1](../../../design/VTR-Design-v1.3.1.md)。

# 客户端 UI 重建说明

## 组织方式

本次替换 MainForm、ConnectDialog、SettingsDialog、BgmForm 与 UI/Field.cs；保留现有服务和配置接口，未修改 Services/、Config/、server/，没有新增 NuGet 依赖。

- `UI/Theme.cs`：统一颜色、像素字体、DPI 换算、圆角与裁切文字。文字使用 Microsoft YaHei UI，数字使用 Cascadia Mono。字体按缩放缓存，避免多窗口切换 DPI 时释放其他窗口正在使用的字体；绿色仅用于发射和正在说话的成员。
- `UI/Field.cs`：`VtrControl` 统一双缓冲、悬停、按下、鼠标捕获、键盘激活和焦点。`FlatButton`、`OptionRow`、`TextField` 继承此基类。按钮禁用 StandardClick，防止一次释放触发两次操作。输入框仅使用无边框 TextBox 以支持中文 IME、光标、选择和密码输入，其余为自绘。
- `UI/SurfaceForm.cs`：对话框基类，统一无边框、标题拖动、DPI、屏幕工作区限制、Escape 和异步操作错误提示。
- `UI/ConsoleLayout.cs`：不依赖 WinForms 的逻辑布局，管理侧栏、成员可用区、坞、PTT、电平与 BGM 的边界及成员折行。绘制与命中测试共用矩形。
- `MainForm`：连接与频道上下文、频道滚动、成员与管理菜单、PTT、事件抽屉。主界面先在逻辑坐标布局，再整体乘一次缩放；命中测试反向换算。图标通过线段绘制。
- 三个对话框：连接窗口提供独立账号/密码输入和保留凭据的错误行；设置提供设备、测试音、PTT 与距离迟滞、SteamVR 重试、缓存信息；播放列表提供广播频道轮换选择、曲目选择、显式播放/停止、上传和滚轮翻页。

所有 Form 使用 AutoScaleMode.None。窗口先确定 DPI 再设置尺寸，限制在工作区内。主窗口为 1120×760 逻辑像素，最小为 960×700；所需的四种截图尺寸独立于实际屏幕，由 PaintCore 直接渲染。

## 添加控件

1. 在 Field.cs 或 UI/ 下继承 VtrControl，仅在 PaintSurface 中绘制；复用 Theme 和 Draw，不添加原生按钮、列表或下拉框。
2. 给控件设置 AccessibleName、TabStop 和可见焦点，控件激活通过 Click。异步操作必须在调用边界捕获异常，不能递归调用事件处理器。
3. 对话框在 LayoutSurface 中通过 Place 设置逻辑位置；主窗口把新的布局区域加入 ConsoleLayout，绘制与命中测试使用同一矩形，不混合物理坐标与逻辑坐标。
4. 长文字使用有界的单行省略，不依赖文字自动换行来安排相邻元素。为重要布局约束扩展 UiLayoutCheck，并在 Windows 上运行 Verify-UI.ps1 查看真实字体。

## 行为与取舍

- 坞采用两排：上排 PTT 和电平/房间，下排 BGM。避免最小宽度下三个区域互相挤压。BGM 展示曲名、播放时间、发起人，点击打开单实例播放列表。
- 成员最多展示 8 人，其余折叠为 +N 人；胶囊最长为可用宽度的三分之一，长呼号省略，确保成员不压到坞。名字的首个 Unicode 文本元素作为头像。自己有“· 你”，说话者有独立 TX 空间。
- 播放列表频道和设置选项采用点击轮换，列表使用滚轮翻页；距离达到最大值后循环回较小值，同时始终维持退出距离大于进入距离。
- 缓存上限由现有 BgmService 的只读属性提供，因此显示服务器限制，修改需在服务端进行；目录入口直接打开本地缓存目录。
- PTT 在鼠标按下或空格按下时开启，在释放、失焦、失去捕获、切换、关闭时关闭；不依赖 SteamVR 初始化成功来推动手动 PTT。距离快照初始值为 NaN，避免未收到追踪数据时误发射。采集在加入频道时启动，PTT 权限来自配方。
- 频道切换、状态轮询、播放列表操作和退出清理通过一个共享信号量串行，避免后台请求覆盖新频道状态或在服务释放后继续操作。播放列表关闭时取消订阅 Changed 并释放计时器。管理菜单仅在有管理权限时显示，服务端仍负责授权。
- 事件最多保留 200 条，抽屉宽 320 逻辑像素，有滑动动画和滚轮历史。服务事件回到 UI 线程，音频活跃时间使用 ConcurrentDictionary。私有内存使用 Process.PrivateMemorySize64。
- 设置与播放列表的完整布局需要任务书定义的最小工作区；小于最小工作区时窗口仍限制在屏幕内，不提供额外的对话框整体滚动。

## 验证结果与尚未完成项

在当前 Linux 环境实际执行：

```
/root/.dotnet/dotnet build src/VTR -c Release -r win-x64 --no-restore
/root/.dotnet/dotnet run --project tools/UiLayoutCheck
```

Release 构建通过，0 error。已有 OpenVR 第三方绑定产生 nullable 警告；离线 NuGet 审计可能产生 NU1900。系统 `/usr/bin/dotnet` 是 .NET 8，必须使用已安装的 `/root/.dotnet/dotnet`（.NET 10）。

UiLayoutCheck 在 1120×760@1.0、1400×950@1.25、1680×1140@1.5、960×700@1.0 全部通过，共 1704 个断言，覆盖区域包含、坞互不重叠、0/1/8/9/80 人、极长呼号宽度、成员折行及折叠位置。

以下四个真实渲染命令均已尝试（使用已构建的 Release，以免重复编译）：

```
dotnet run --project src/VTR -c Release --no-build -- --render out-100.png 1120x760 1.0 demo
dotnet run --project src/VTR -c Release --no-build -- --render out-125.png 1400x950 1.25 demo
dotnet run --project src/VTR -c Release --no-build -- --render out-150.png 1680x1140 1.5 demo
dotnet run --project src/VTR -c Release --no-build -- --render out-min.png 960x700 1.0 demo
```

**四次均被环境阻止，exit 2：`run-detectors: unable to find an interpreter for …/VTR.exe`。当前机器没有 Windows Desktop Runtime 或 Wine，访问仓库记录的 Windows 测试机也被沙箱拒绝（`socket: Operation not permitted`）。因此没有生成截图，无法声称完成字体、裁切、实际 DPI 和交互的视觉验收。几何检查不替代截图检查。**

Windows 上运行：

```powershell
powershell -ExecutionPolicy Bypass -File tools/Verify-UI.ps1
```

脚本生成任务书要求的四张截图到 `docs/ui-rebuild-renders/`，并生成长名称、32 人折叠、抽屉、设置、连接和带当前播放高亮的播放列表预览。渲染参数使用 invariant culture；失败返回非零退出码。脚本检查退出码及文件存在。生成后仍需逐图核查文字与控件，并在 Windows 上测试 IME、PTT、设备切换、输出音、上传和错误恢复；本环境未执行这些真实硬件/桌面交互。

提交也受到环境限制：已执行 `git add … && git commit -m "Rebuild client UI with DPI-aware custom controls and responsive layouts"`，Git 在暂存前失败：`Unable to create …/.git/index.lock: Read-only file system`。当前 `.git` 被挂载为只读，因此未创建提交；源码与本说明均已保存在工作区。完整补丁另存 `/tmp/vtr-ui-rebuild.patch`，不含构建产物。
