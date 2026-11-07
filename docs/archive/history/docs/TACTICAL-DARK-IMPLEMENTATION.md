> 历史资料，已失效，仅用于回溯；实施遵循 [v1.3.1](../../../design/VTR-Design-v1.3.1.md)。

# Tactical Dark client implementation — 2026-11-07

Based on both UI-Dev instructions, all seven PNG sketches, the GUI implementation plan, architecture design, PoC report, and the existing client/server implementation.

## Investigation and implementation

The existing .NET 10 WinForms client already supplied LiveKit voice, OpenVR background sampling, microphone/output mixing, hysteresis/debounce PTT, three login methods, server-driven BGM playback and administrator moderation calls. The previous UI coupled viewing a channel to transmission and discarded the server's `listen` recipe. Existing room entries also retained their publishing role after target changes.

The implementation keeps those services and adds:

- Shared Tactical Dark lobby and VR workspaces. Viewed channel, joined channels and transmit target are separate state. Selecting a sidebar item only views it; join, leave and transmit use the existing session endpoints. Ordinary broadcast sources are status-only; authorized broadcasters can enter their broadcast channel.
- Complete current-server recipe handling: nullable `talk`, `listen`, `bindings`, joined IDs and transmit ID; deduplication by channel ID. Only `talk` can publish. A publishing-role change rebuilds the affected room rather than retaining the previous token/track role. Mute calls no longer race independent background unmute tasks.
- Server session polling detects membership, mute and transmit changes. Poll errors stop local transmission. Media disconnects stop transmission and require a release/hand withdrawal before another attempt. Target changes are rejected while PTT is active.
- VR workspace with previous/next and direct joined-channel selection, hold-to-talk, emergency mute, device/hand distances and a schematic HMD diagram. The emergency gate covers manual and VR input.
- A configurable exact-combination interpreter for each enabled hand, three presets, four combinations, next/previous single-press actions, a 90 ms chord disambiguation window, distance hysteresis, debounce, live read-only input testing and persisted configuration. Input testing suspends actual transmission and switching. No temporary transmit override is implemented (optional in the prompt).
- Local-only SAPI feedback: off, tone, configured short name, full name or tone plus short name. Speech purges obsolete announcements; the default short name falls back to the full name until configured, rather than truncating characters. Local short names are editable on existing channels in channel management.
- Login health test, remembered login and automatic login. Credentials use current-user Windows DPAPI under LocalAppData; cleartext credentials and media/session tokens are not written to the config. Old plaintext credentials are not reused. Server address/callsign and input preferences remain in the existing config format.
- Channel creation/edit/copy/delete and per-user grants through the existing separate administrator login. Description, comma-separated tags, access type, kind for new channels, broadcast binding selection and local spoken names are editable. Existing channel kind is fixed because PATCH does not support changing it. Administrator credentials are cleared after login and the admin header is cleared when changing servers.
- Member management supports multiple selection, mute/unmute, immediate server removal without a ban, and a distinct 24-hour server ban, with confirmation. Administrator ban records are available. The existing server kick endpoint removes all channel relationships; the UI labels that scope explicitly instead of promising a channel-only removal.
- Multi-participant broadcast console with online participant data, shared playlist controls, upload, next, loop, remove/clear, local volume and ducking. Control requires direct membership and channel manage permission in the UI; server checks still apply. Multiple bound broadcast playlists play through separate lightweight existing BGM service instances. Any received voice above the activity threshold or local PTT ducks music; gain recovers gradually. No exclusive host/controller is modeled.

Primary files: `MainForm.cs`, `MainForm.Workspaces.cs`, `InputDialog.cs`, `ChannelEditorDialog.cs`, `MembersDialog.cs`, login/settings/BGM dialogs, configuration, `ControlClient`, `InputMapping`, `PttController`, `RoomVoice`, `BgmService`, and shared layout/surface code. No new NuGet packages or server endpoints were added.

## Build and verification

Use `/root/.dotnet/dotnet`; the system `/usr/bin/dotnet` is .NET 8.

```sh
/root/.dotnet/dotnet build src/VTR -c Release -r win-x64 --no-restore
/root/.dotnet/dotnet publish src/VTR -c Release -r win-x64 --self-contained true --no-restore -o dist/VTR-Tactical-Dark
/root/.dotnet/dotnet run --project tools/ClientStateCheck
/root/.dotnet/dotnet run --project tools/UiLayoutCheck
```

Release build and self-contained Windows publication pass. The existing generated OpenVR binding produces nullable warnings. The published directory includes the Windows runtime, `VTR.exe`, `openvr_api.dll` and `livekit_ffi.dll`.

ClientStateCheck exercises the actual API adapter, mapping and PTT code without hardware or network: 18 assertions cover exact per-hand matching, disabled/untracked hands, grip press edges, chord suppression, in-flight transmission, emergency mute, nullable/empty recipes, deduplication, only one publisher, preservation of listening membership, and persistent server mute state.

UiLayoutCheck checks the same bounds used by the painter: 468 assertions across 1120×760, 1400×950, 1680×1140 and 960×700, each at 100/125/150%. If the physical viewport cannot fit 960×700 logical pixels at the requested DPI, the main workspace fits its layout to the viewport. Dialogs provide scrolling when the desktop work area is too small.

`--render` is retained. Added fixtures: `demo-vr`, `input`, and `channels`; existing fixtures remain. Run `tools/Verify-UI.ps1` on Windows for the normal four size/scale cases and extended fixtures. Actual commands were attempted here at 1120×760@100%, 1400×950@125%, 1680×1140@150%, and 960×700@100%; all fail before startup with `run-detectors: unable to find an interpreter ... VTR.exe`. There is no Windows Desktop runtime or Wine on this host. **No new screenshots were generated, and actual visual rendering, DPAPI/SAPI, voice/PTT hardware, live server operations and multi-user BGM require Windows validation.** Geometry checks are not visual acceptance.

## Server boundaries and remaining validation

- There is no public authentication-capability discovery endpoint. The UI tests `/healthz` and explains that available login modes are checked at authentication; it does not invent capabilities.
- The members endpoint returns media room participants, not broadcaster versus bound-listener roles, remote device health or each member's transmit target. The console labels participants/listeners together and does not fabricate those metrics. Full remote detail and a server mute-history list require additional server data. Ban records require the existing admin state endpoint.
- Channel PATCH has no spoken-name field, so short names are local overrides. The server supports one playback state per broadcast channel; the UI does not invent named playlist collections or synchronized pause states.
- The window is a SteamVR desktop-view control surface, not an injected VR overlay. Existing OpenVR/LiveKit code remains and needs live hardware regression testing.

## Commit limitation

The requested staging command was attempted. Git failed with `fatal: Unable to create '/root/workspace/vtr/.git/index.lock': Read-only file system`. This environment exposes `.git` read-only, so no commit was created. `docs/tactical-dark-source.patch` contains the implementation, checks and these notes, excluding unrelated pre-existing ZIP deletions, supplied UI-Dev files, mockups, build outputs and the patch itself. Once Git metadata is writable, stage the source/checks/notes and commit normally.
