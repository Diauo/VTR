# Batch 6 UI rewrite — validation

2026-11-07. No commit made. Server source is unchanged.

## Implementation

Deleted the old dialogs, workspace partial and all old UI helpers. `MainForm.cs` and `UI/Log.cs` are complete replacements. The new UI uses `Services/` and `Config/`; no old UI source was read or reused.

The new 96-DPI scene and GDI backend serve both the live WinForms window and native `--render`. The form uses `AutoScaleMode.None`, a 1120×760 logical client area and a 960×700 logical minimum. Native edit fields and context menus provide text entry and service actions; Tab/Enter navigate the drawn controls, SPACE holds PTT and F12 toggles emergency mute.

Implemented views: login, lobby, broadcast exclusive state, VR controls, members, BGM, settings, and persistent status. A separate administrator channel editor supports create/edit/delete, broadcast bindings and listen/transmit grants. Non-administrators have no management navigation or moderation menu.

Authentication detection uses server `authModes`. Channel double-click selects through `SelectChannelAsync`; normal-channel right-click uses join/leave without selecting a transmitter. Broadcast entry is explicitly a double-click operation: the existing broadcast join API also changes the transmitter, so its right-click entry is disabled and labeled “双击进入广播（独占）”. During broadcast exclusivity, other join actions are disabled. Exiting a broadcast does not restore old memberships.

The coordinator uses the existing multi-room voice, audio, PTT, mapping, feedback, BGM and credential APIs. Safety events force OFF; refreshes with unchanged recipe versions do not interrupt PTT. BGM instances are keyed by broadcast ID; local playback is disabled for administrator asset browsing outside received rooms. Device changes, playback controls, cache cleanup and moderation use service responses before reporting success.

Existing public service signatures are preserved. Additions: typed HTTP status on an additional `ApiException` constructor, explicit unused-cache cleanup, and a local BGM playback gate for asset browsing.

## Artifacts

- Windows self-contained publish: `dist/batch6-win-x64/VTR.exe` (keep the whole directory).
- [Preview gallery](batch6-renders/index.html): 36 PNGs, nine views × four requested dimensions/scales.
- Preview backend: the **same production scene/layout code**, recorded by `tools/ScenePreview`, then rasterized with Pillow on Linux. These are **not native Windows GDI captures**. Font metrics can differ.
- Native Windows reproduction: `powershell -ExecutionPolicy Bypass -File tools/Verify-UI.ps1`. It publishes and runs all 36 native captures under `docs/batch6-native-renders`.

Native CLI examples:

```powershell
.\dist\batch6-win-x64\VTR.exe --render overview.png 1120x760 1.0 demo
.\dist\batch6-win-x64\VTR.exe --render settings.png 1680x1140 1.5 demo:settings
.\dist\batch6-win-x64\VTR.exe --render live.png 1120x760 1.0 api
```

Fixtures: `demo`, `demo:login`, `demo:lobby`, `demo:broadcast`, `demo:vr`, `demo:members`, `demo:bgm`, `demo:settings`, `demo:manage`. `api` uses local configured credentials and propagates connection failures instead of substituting demo data.

## Checks run

| Check | Result |
|---|---|
| .NET 10 Release publish, `-r win-x64 --self-contained true` | Passed, 0 errors; existing third-party OpenVR nullable warnings |
| ClientStateCheck | Passed, 41 assertions |
| UiLayoutCheck | Passed, 11,158 assertions over all sizes/views and admin/non-admin navigation, control bounds/overlap, auth capabilities, PTT hold and passive BGM gates |
| ScenePreview | Passed, 36 scenes; no overlapping or out-of-bounds hit regions |
| Pillow preview export | Passed, 36 PNGs at 1120×760@1, 1400×950@1.25, 1680×1140@1.5, 960×700@1 |
| `server/test_penalty.py` | Passed, 8 tests |
| `server/test_relations.py` | Passed, 9 tests |
| `server/test_bgm_state.py` | Passed, 9 tests |
| `server/test_admin.py`, `test_control.py`, `test_bgm.py`, `test_anon_boundary.py`, `test_exclusive_mute.py`, `test_multichannel.py` | Attempted; blocked by socket creation: `[Errno 1] Operation not permitted` |
| Native Windows `--render` | Attempted; blocked on Linux (Windows executable/runtime cannot load; no Wine/Windows device available) |
| `git diff --check` | Passed |

Build and test logs are saved under `/tmp/vtr-batch6-*` on this host. The six integration suites were not validated; no assertion is made that all nine suites pass.

## 待实机验证 / remaining limitations

Native GDI rendering at all four scales, interaction, device enumeration/switching, actual test-tone loopback, VR gestures/background focus, PTT release/rearm, LiveKit media, BGM synchronization and real moderation require Windows/hardware verification. Portable geometry checks do not establish native text metrics or end-to-end behavior.

The current ordinary member API exposes media-room participants without other users' mute flags or authoritative active broadcast membership. The UI shows mute flags for the local session and, for administrators, from `AdminStateAsync`; it cannot invent flags unavailable to a normal session. Broadcast room occupancy is media presence, not a promised exact passive-listener total. No server API was changed to fill these gaps.
