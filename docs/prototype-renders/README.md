# Clickable prototype v4 acceptance

The self-contained Windows x64 executable is [VTR.exe](../../dist/prototype-win-x64/VTR.exe). Keep the published folder together.

The prototype starts with the login modal. Click **连接** to enter the workspace. All data and changes stay in memory. No services, device discovery, server requests, clipboard writes, settings writes or actual uploads run. `Services/` and `server/` remain unchanged; services, configuration and native runtime integrations are excluded from the executable.

## Interaction paths

- Six top tabs switch 大厅 / 广播 / VR / 频道管理 / 设置 / 权限管理. The two management tabs require `PrototypeState.Admin` (true by default). Click the callsign to open 登录; click 已连接 to open 断线重连.
- The channel column separates 广播频道 from 语音频道. Broadcast rows have a black background, white text, double vertical bars and `[独占]` / `[广播中]`. Selecting the broadcast row opens 广播 automatically. 开始广播 / 停止广播 simulates exclusive occupancy; while occupied, voice-channel 加入收听 is disabled and explains `广播进行中，独占`.
- VR uses 发射 / 向前循环切换 / 向后循环切换 mappings and a fourth function, 切换到临时频道, referring to its independent list. Every mapping has exclusive, required 左手 / 右手 radio controls and independent 扳机 / 握持 square checkboxes. Clicking the selected hand keeps it selected. New temporary entries start without a hand and show red `未选择手柄` until configured; mappings without exactly one hand cannot trigger. Entire rows invert on hover. The header explains single-hand binding and the proximity thresholds. ＋ 添加临时频道 opens a channel picker; 删除 removes a row. More than two entries exposes ↑ / ↓ to scroll without compressing the layout. Distance sliders and the five announcement radio options remain clickable.
- 权限管理 has a 200px role column, editable role configuration and a 260px member column. The initial roles are 战争铁匠 [管理], 凡人辅助军, 后勤辎重队, and 前线督导. Only 战争铁匠 initially has management access. ＋ 新建角色 adds an editable role without management access or channel restrictions. 保存 keeps its name, description, is_admin switch and channel choices in memory. Renaming updates role labels throughout the prototype. No automatic role assignment flag exists. Roles may have zero channel restrictions. 删除角色 opens a confirmation with the affected member count (six in the roles-delete fixture). The last management role instead shows an explanation and a single 知道了 button; deletion is also blocked in the state handler. Other deletions remove that role from members and channel restrictions. 无身份 members appear in no role's member list.
- Click a member to replace the selection; Shift selects a range, Ctrl adds/removes individual members, and Ctrl+Shift adds a range. Selected rows use white text on black with a left bar. Right-clicking within a selection preserves it. The menu order is 授予身份 ▸ / 禁言 / 解除禁言 / 移出服务器 / 封禁 24 小时 / 强制移动到…. 授予身份 opens a four-role submenu alongside the parent menu; granting updates every selected member's role tag. Roles held by all selected members show a check mark in the submenu. Members without roles show gray 无身份; 松涛 demonstrates this in the roster. The top bar shows the current callsign and own role, falling back to 无身份. Users without management access do not see 授予身份.
- In 频道管理, 新建 and 编辑 open 频道编辑. 可进入的角色 lists the current roles with square checkboxes and explains `未勾选任何角色时，所有玩家均可进入`. New drafts start with no role restrictions. Saving zero checked roles is enabled and makes an existing channel public; reopening preserves the empty selection. The channel detail then displays `访问：所有人`. Role/channel restriction edits update both sides of the in-memory relationship. The admin render shows this editor. Broadcast binding controls remain disabled.
- In 登录, authentication tabs reveal the matching fields; 错误详情 stacks a second modal. ESC closes only the top modal. In 广播, 上传 opens BGM 上传; 开始上传 changes only the fake progress bar. 移出服务器 / 封禁 24 小时 open 处罚确认.
- Buttons show a two-second `已点击：…` toast. Inputs accept text; checkboxes, radio controls, dropdowns and sliders update locally. Tab / Shift+Tab focus controls; Enter activates them. Focused sliders accept Left / Right. Space holds PTT, F12 toggles emergency mute, and [ / ] cycle joined voice targets. PTT releases on mouse/key release, lost capture or window deactivation.

The roster still has 12 members: 全体广播 3, 公共频道 6, 指挥频道 0, and 3 unjoined members (`—` / `空闲`). Counts and soft-capacity occupancy derive from this roster. All 12 rows fit at the required sizes. Overflow uses a right-column scrollbar (drag, wheel, or focused Up/Down/Home/End), preserving 32px rows. The lobby fixture demonstrates a Shift range (秋风 through 青山) plus a separate Ctrl selection (远航).

## Build and validation

```sh
dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 --self-contained true -o dist/prototype-win-x64 -p:NuGetAudit=false
dotnet run --project tools/UiLayoutCheck -c Release -p:NuGetAudit=false
dotnet run --project tools/ScenePreview -c Release -p:NuGetAudit=false -- docs/prototype-renders
python3 tools/ScenePreview/rasterize.py docs/prototype-renders
```

The layout and interaction checker exercises all views and modals at 1120×760, 1680×1140@1.5, 960×700 and 1440×1050@1.5, both management-access states, control bounds, overlapping hit regions, font sizes, modal isolation, exclusive hand selection, missing-hand warnings, the single management flag, role creation and renaming, last-management-role deletion protection, delete confirmation/cancellation, public channel saves and role/channel persistence, role-less roster/top-bar identities, checked grants, Shift/Ctrl selection, batch grants and the two-panel submenu, temporary-channel addition/deletion/scrolling, broadcast exclusivity, sliders and the render parser.

Native Windows rendering supports:

```powershell
.\dist\prototype-win-x64\VTR.exe --render lobby.png 1120x760 1 demo --screen lobby
```

Allowed screens: `login|lobby|broadcast|vr|admin|roles|roles-delete|settings|confirm|upload|error|disconnect`.

These **18 PNGs** were rendered on Linux from the exact production `PrototypeScene` drawing commands using the portable rasterizer. They are scene renders, not native Windows GDI screenshots. Interactive Windows launch, IME and native GDI rendering require a Windows machine. The rasterizer rejects clipped fixture text; accompanying JSON files preserve each screen's drawing commands.

## Required images

| Size / scale | Screens |
| --- | --- |
| 1120×760 @1 | [lobby](lobby-1120x760@1.png), [broadcast](broadcast-1120x760@1.png), [VR](vr-1120x760@1.png), [admin](admin-1120x760@1.png), [roles](roles-1120x760@1.png), [role deletion](roles-delete-1120x760@1.png), [settings](settings-1120x760@1.png), [login](login-1120x760@1.png), [confirm](confirm-1120x760@1.png), [upload](upload-1120x760@1.png), [error](error-1120x760@1.png), [disconnect](disconnect-1120x760@1.png) |
| 1680×1140 @1.5 | [lobby](lobby-1680x1140@1.5.png), [VR](vr-1680x1140@1.5.png), [roles](roles-1680x1140@1.5.png), [broadcast](broadcast-1680x1140@1.5.png) |
| 960×700 @1 | [lobby](lobby-960x700@1.png), [VR](vr-960x700@1.png) |

Validation: self-contained win-x64 publish completed with 0 warnings / 0 errors; the checker passed 149,229 assertions; scene generation and rasterization passed for all 18 required renders. On this Linux host, the installed .NET 10 SDK was invoked at `/root/.dotnet/dotnet` with `DOTNET_CLI_HOME=/tmp/vtr-prototype-dotnet` and cached `NUGET_PACKAGES=/root/.nuget/packages`. Native Windows interaction remains unverified here.
