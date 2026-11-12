# Clickable prototype acceptance

The executable is published at `dist/prototype-win-x64/VTR.exe`. Keep the published folder together; the build is self-contained for Windows x64.

The prototype starts with the login modal. Click **连接** to enter the workspace. All data and changes stay in memory. No services, device discovery, server requests, clipboard writes, settings writes or actual uploads run. `Services/` and `server/` remain unchanged; services, configuration and native runtime integrations are excluded from the executable.

## Interaction paths

- Top tabs switch 大厅 / 广播 / VR / 频道管理 / 设置. The admin tab disappears when `PrototypeState.Admin` is false.
- Click the callsign in the top bar to open 登录; click 已连接 to open 断线重连.
- In 登录, the authentication tabs reveal the matching fields; 错误详情 opens a second modal. ESC closes only the top modal.
- In 频道管理, 新建 and 编辑 open 频道编辑. Select 全体广播 to see disabled binding controls. Granting transmit also grants listen.
- Right-click a channel for join/listen/leave/edit actions. Right-click a member for moderation and the force-move submenu. 移出服务器 and 封禁 24 小时 open 处罚确认.
- In 广播, 上传 opens BGM 上传; 开始上传 changes only the fake progress bar.
- Buttons and menu selections show a two-second `已点击：…` toast. Inputs accept text without validation; switches and radio controls update visually; dropdowns select fake options; slider knobs follow the pointer and update their numbers.
- Tab / Shift+Tab focus controls; Enter activates them. Focused sliders accept Left / Right. Space holds PTT, F12 toggles emergency mute, and [ / ] switch fake targets. Switching is disabled for a broadcast target. PTT releases on mouse/key release, lost capture or window deactivation.

## Build and validation

```sh
dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 --self-contained true -o dist/prototype-win-x64 -p:NuGetAudit=false
dotnet run --project tools/UiLayoutCheck -c Release
```

The layout and interaction checker exercises all views and modals at 1120×760, 1680×1140@1.5, 960×700 and 1440×1050@1.5, both administrator states, control bounds, overlapping hit regions, font sizes, modal isolation, menu paths, disabled actions, dropdown selection, slider endpoints, grant dependencies and the render argument parser.

Native Windows rendering uses the requested command:

```powershell
.\dist\prototype-win-x64\VTR.exe --render lobby.png 1120x760 1 demo --screen lobby
```

Allowed screens: `login|lobby|broadcast|vr|admin|settings|confirm|upload|error|disconnect`.

These 16 PNGs were rendered on Linux from the exact same `PrototypeScene` drawing commands using the portable rasterizer. They are production scene renders, not native Windows GDI screenshots. Interactive Windows launch, IME and native GDI rendering still require a Windows machine.

```sh
dotnet run --project tools/ScenePreview -c Release -- docs/prototype-renders
python3 tools/ScenePreview/rasterize.py docs/prototype-renders
```

The rasterizer fails if fixture text would be clipped. JSON files preserve the drawing commands used for each PNG.

The second correction pass uses one roster of 12 members: 全体广播 3, 公共频道 6, 指挥频道 0, and 3 unjoined members (`—` / `空闲`). Channel counts, the member total and soft-capacity occupancy come from that roster. All 12 rows fit at the required window sizes; overflow uses a right-column scrollbar (drag, mouse wheel, or focused Up/Down/Home/End) with the existing 32px row height. The layout checker also verifies an overflowing roster and join/leave count changes.

## Required images

| Size / scale | Screens |
| --- | --- |
| 1120×760 @1 | [login](login-1120x760@1.png), [lobby](lobby-1120x760@1.png), [broadcast](broadcast-1120x760@1.png), [VR](vr-1120x760@1.png), [admin](admin-1120x760@1.png), [settings](settings-1120x760@1.png), [confirm](confirm-1120x760@1.png), [upload](upload-1120x760@1.png), [error](error-1120x760@1.png), [disconnect](disconnect-1120x760@1.png) |
| 1680×1140 @1.5 | [lobby](lobby-1680x1140@1.5.png), [VR](vr-1680x1140@1.5.png), [broadcast](broadcast-1680x1140@1.5.png), [admin](admin-1680x1140@1.5.png) |
| 960×700 @1 | [lobby](lobby-960x700@1.png), [VR](vr-960x700@1.png) |
