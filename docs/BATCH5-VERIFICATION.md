# Batch 5 implementation and verification

Implemented source-aware manual release on window deactivation and minimization,
without clearing VR gestures. PTT now has IDLE / TRANSMITTING / SAFE_OFF states.
Tracking loss (including a previously tracked hand), disconnect, loss of transmit
eligibility, recipe/target changes, emergency mute and permission restoration enter
SAFE_OFF. Held manual and raw VR inputs cannot unlock it: eligibility must recover
and all triggers must be released before a new trigger can transmit. Switching
stops transmission before the request and requires a new trigger after completion.
Emergency mute remains above manual PTT, which remains above VR gestures.

Ducking uses the exact source room for remote speech and the selected transmit
channel for local PTT. It changes only that broadcast player's BGM, uses -12 dB,
keeps the existing switch, and advances the existing smooth volume recovery on
the client timer. Removed the separate local-PTT callback that could overwrite
remote speech attribution. No UI layout, controls, or existing copy changed.

The shared cache protects only open playback and new-playback downloads, including
across multiple broadcast players. Other files are evicted by last-use mtime.
Downloads are written to unique temporary files and verified for SHA-256 and size
before promotion; failures delete the temporary file and emit an error. Cache hits
are also verified. Cache usage and protection/deletion reasons are exposed on the
service and logged through the existing event log when over limit; the configured
limit is unchanged. Stop and download completion retry trimming.

Validation:

- .NET SDK 10.0.403: `dotnet run --project tools/ClientStateCheck` passes 41
  assertions, covering release locking, tracking loss, desktop rearming, ducking
  attribution, playback position, LRU order/protection/overage and SHA-256.
- `dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 --self-contained true
  -p:PublishSingleFile=false -o /tmp/vtr-batch5-publish` succeeds with zero errors.
  Existing third-party OpenVR nullable warnings remain.
- `server/test_bgm_state.py`: 9 tests PASS; `server/test_penalty.py`: 8 tests
  PASS; `server/test_relations.py`: 9 tests PASS. These use isolated temporary
  databases and mocked LiveKit.
- `git diff --check` passes. No server source changes. No commit created.

Unverified / 待实机验证:

- Six HTTP suites (`test_admin`, `test_anon_boundary`, `test_bgm`, `test_control`,
  `test_exclusive_mute`, `test_multichannel`) were attempted against their default
  isolated endpoint 127.0.0.1:49061. All are blocked by sandbox socket creation
  (`Operation not permitted`). A full nine-suite PASS is therefore unverified.
- VR gestures, tracking restoration, actual controller release, Windows focus /
  capture behavior, emergency mute and channel switching with physical inputs.
- Real audible per-channel ducking, smooth recovery and the disable switch on
  Windows audio hardware with simultaneous broadcast players.
- Real HTTP download corruption/cancellation, concurrent broadcast downloads and
  filesystem eviction under Windows file locks. Pure hash/LRU checks pass; the
  complete Windows download/playback integration has not run here.

No production service or database was accessed.
