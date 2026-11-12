# Batch 9 audio wiring

Implemented `docs/BATCH9-AUDIO.md`. No commit was created.

The self-contained Windows x64 publish is `dist/batch9-win-x64/VTR.exe`.
Keep the complete directory together, including `livekit_ffi.dll` and
`openvr_api.dll`. The publish log is `dist/batch9-publish.log`.

## Implementation

- Login, channel changes, control-session recovery and media-room recovery fetch
  the current recipe. A monotonic 30-second check reapplies only changed versions.
  Recipe operations share the session gate. The checkout did not have the
  documented `RecipeAsync` method or endpoint, so both were added:
  `GET /api/session/recipe?sid=...`. The control server must include this route;
  this task does not deploy the server.
- Each room has a separate transport and, for permitted `talk`, its own muted
  source/track. Listen and binding rooms cannot publish. Connections, including
  publication, time out after eight seconds. Independent retries use
  1/2/4/8/15/15/... seconds. SDK reconnect events invalidate the old room before
  starting this policy. Removal, identity changes and permission changes cancel
  obsolete attempts, dispose transports and ignore late callbacks.
- Receive arbitration selects the highest numeric priority for each identity,
  with deterministic ties, fallback on mute/unsubscribe/disconnect, and no local
  echo. Replacing a selected stream removes its playback buffer first.
- Capture assembles PCM16, 48 kHz mono into 960-sample / 20 ms frames, regardless
  of callback boundaries. RMS maps -60..0 dB to the meter's 0..1 range. Only an
  active PTT state forwards frames. Each enabled publisher has at most one frame
  in flight. Release mutes the track, cancels pending writes and clears its queue.
- Device changes close PTT first and discard partial capture data. Failed input
  selection falls back to system default with a notice. Unexpected stops and
  capture/send/mute failures report SAFE_OFF; a recovered device still requires
  released inputs before transmitting again. Capture restart is generation
  checked so logout/shutdown cannot revive it.
- Keyboard, optional mouse side button, held UI button and background SteamVR
  samples drive `PttController`. Focus loss releases keyboard/mouse only. The VR
  page's saved exact hand/button mapping uses the configured distance/debounce
  values, defaulting to 0.20 / 0.28 m / 80 ms. Manual PTT cannot bypass VR entry
  debounce when released. F12 suppresses repeat toggles and works during editing.
- Emergency mute calls `ForceOff("manual")` and stays latched until toggled again;
  held inputs cannot resume it. The self row reads `已静音`. The footer's existing
  placeholder slot now provides the same emergency action; body geometry stays
  unchanged. SAFE_OFF is red, with the full reason also available as a tooltip.
  Live status includes connected room counts, media/control reconnection, RMS,
  real VR tracking, member speech levels and a self-transmit marker.
- Received broadcast BGM services subscribe to room state and refresh playback.
  Batch 9 ducking uses audible selected remote voice, retaining activity for
  300 ms of silence, and changes only BGM gain. Music controls/library/upload
  remain Batch 10 work. Configuration keys are `ptt_key=Space`,
  `mouse_ptt_button=0` (off; 1/2 select a side button), `duck_gain=0.25118864`, and
  `ducking_enabled=1`.

## Validation on this Linux host

- Release win-x64 self-contained publish: **0 warnings, 0 errors**. Verified the
  executable, Windows runtime, native RTC library and OpenVR runtime are present.
- `tools/AudioWiringCheck`: **60 assertions** using the production room/PTT/frame
  policy and fake transports. Covers exact framing/RMS, thresholds and debounce,
  source release, emergency and device locks, notification from idle SAFE_OFF,
  talk-only sending, multiple publisher fanout, immediate queue clear, identity
  priority/fallback, stale callbacks, role changes, send/unmute failures,
  independent connection timeouts and continued capped retries beyond five tries.
- `tools/SessionWiringCheck`: **161 assertions**, including login recipe fetch,
  30-second unchanged/changed versions and media/control recovery.
- `tools/ClientStateCheck`: **41 assertions**.
- `tools/AdminWiringCheck`: **83 assertions** against isolated real ASGI routes.
  Its geometry check now explicitly checks the footer emergency hit region while
  retaining the frozen body bounds and overlap checks.
- `tools/UiLayoutCheck`: **149,229 assertions**.
- Python relationship/recipe route suite: **12 tests**, including authenticated
  refresh, unchanged memberships/version, empty recipes and checked mute tokens.
- All **18 demo scene command streams** equal the checked-in baselines. All 18
  portable preview PNGs are pixel-identical. Artifacts: `dist/batch9-renders`.
  `Program` still routes `--render ... demo --screen ...` before constructing
  `MainForm`, so rendering does not initialize capture, OpenVR or RTC services.
- `git diff --check` passes.

Native Windows GDI execution, actual capture/device switching, audible remote
playback/ducks, SteamVR background gestures, a ten-second network outage between
two real clients, release with no audible tail, end-to-end latency below 300 ms,
and idle working set at or below 150 MB remain **unverified**. Fake transports
and portable preview images are not hardware or native renderer acceptance.

## Reproduce

Use the installed .NET 10 SDK (`/root/.dotnet/dotnet` on this host), with
`DOTNET_CLI_HOME=/tmp/vtr-prototype-dotnet` and
`NUGET_PACKAGES=/root/.nuget/packages` where needed. The system `dotnet` is .NET 8.

```sh
dotnet run --project tools/AudioWiringCheck -c Release -p:NuGetAudit=false
dotnet run --project tools/SessionWiringCheck -c Release -p:NuGetAudit=false
dotnet run --project tools/ClientStateCheck -c Release -p:NuGetAudit=false
dotnet run --project tools/AdminWiringCheck -c Release -p:NuGetAudit=false
dotnet run --project tools/UiLayoutCheck -c Release -p:NuGetAudit=false
PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s server -p test_relations.py
dotnet run --project tools/ScenePreview -c Release -- dist/batch9-renders
python3 tools/ScenePreview/rasterize.py dist/batch9-renders
dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 --self-contained true \
  -o dist/batch9-win-x64 -p:NuGetAudit=false --ignore-failed-sources
```

On Windows, native rendering can be exercised without a server or devices:

```powershell
.\dist\batch9-win-x64\VTR.exe --render lobby.png 1120x760 1 demo --screen lobby
```
