# Batch 6 round 2

Implemented the requirements in BATCH6-UI-ROUND2.md. No commit created. Existing workspace changes were preserved.

The card dashboard composition was replaced with an authentication gate and an application shell. Disconnected users see only login. Connected users see a channel rail, one active workspace, a member/BGM rail and status bar. Authentication capabilities, channel join/leave and double-click selection, exclusive broadcasting, administrator context menus, native credential editing, BGM playback, audio device selection and channel CRUD/bindings use the existing coordinator and services. VR mapping, distances, debounce and feedback apply through SavePreferences immediately. Buttons have borders, hover, selection, keyboard focus and disabled feedback. Minimum logical client area is 960×760.

## Published output

Self-contained Windows x64 application: `dist/batch6-round2-win-x64/VTR.exe`. Keep the entire publish directory.

```powershell
.\dist\batch6-round2-win-x64\VTR.exe --render lobby.png 1120x760 1.0 --screen lobby
.\dist\batch6-round2-win-x64\VTR.exe --render vr.png 1680x1140 1.5 --screen vr
```

Screens: `login|lobby|broadcast|vr|members|bgm|settings|admin`. Default demo render now opens the lobby. Old `demo:<page>` arguments remain compatible. The authenticated API fixture remains available as `api` without `--screen`; screen selection uses deterministic demo fixtures.

## Render delivery and checks

[Gallery](batch6-round2-renders/index.html): eight 1120×760@1 images, plus login/lobby/vr at 1680×1140@1.5 (11 PNGs). JSON drawing commands accompany each PNG.

- Release self-contained publish passed (existing OpenVR nullable warnings).
- UiLayoutCheck passed: 19,562 assertions across four sizes and both roles, including bounds, hit-region overlap, authentication gating, BGM permissions, and four VR mappings.
- ClientStateCheck passed: 41 assertions.
- ScenePreview passed: zero geometry failures for all 11 requested outputs.
- All eight view previews were visually inspected; high-DPI output dimensions verified.
- `git diff --check` passed.

The PNGs are portable Linux rasterizations of the production scene, not native Windows GDI captures. Windows, audio/VR hardware, live network interaction and native text metrics could not be verified on this Linux host. `tools/Verify-UI.ps1` now invokes `--screen` for the exact 11 required native captures on Windows. No new live-service or hardware verification is claimed.
