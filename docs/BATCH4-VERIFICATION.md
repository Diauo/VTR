# Batch 4 implementation and verification

Implemented the BGM server state machine, active broadcast membership gate,
post-commit LiveKit state notifications, HTTP snapshots, and client subscription.
Commands support `action=play|pause|resume|stop|set-loop` on
`POST /api/channels/{cid}/playback`; pause/resume/stop also accept
`POST /api/channels/{cid}/playback/{action}`. Legacy assetId play/stop bodies
remain supported. Notifications use topic `vtr.bgm.state` and LiveKit's RELIABLE
packet kind (`kind=0`). Client tokens and participant permission updates set
`canPublishData=false`; the control service does not consume client data packets.

Playback migrations inspect PRAGMA table_info and preserve revision on restart.
Legacy rows without a status migrate to a normalized stopped state. Duration is
probed from the stored audio with `ffprobe` when starting playback and persisted
in playback.duration_ms. The server runtime needs ffprobe on PATH; invalid or
unreadable duration returns 400 without changing playback. Non-looping expiry is
settled transactionally before HTTP playback/list reads and commands.

Client data handling filters room/topic/server participant origin and revision.
HTTP corrects the server clock and state every 30 seconds, and upon joining or
reconnecting. Local progress checks use the calibrated clock and a 300 ms seek
threshold. Download completion checks the current snapshot before starting audio.
Pause/resume and stop button states follow the server status. Ducking uses the
broadcast channel of local PTT or received audio.

Validation in this workspace:

- `python3 server/test_bgm_state.py`: 9 tests pass, isolated temporary SQLite and
  mocked LiveKit. Covers migration, revision persistence, transitions, invalid
  commands/offsets, idempotent stop/loop, active membership including admin denial,
  second-member override, concurrent revisions, token claims, notification payload,
  SendData failure after commit, expiry and loop reanchoring.
- `python3 server/test_penalty.py`: 8 tests pass.
- `python3 server/test_relations.py`: 9 tests pass.
- .NET SDK 10.0.403: `dotnet publish src/VTR/VTR.csproj -c Release -r win-x64
  --self-contained true -p:PublishSingleFile=false -o /tmp/vtr-batch4-publish`:
  succeeds with zero errors; existing OpenVR nullable warnings remain.
- Python syntax and `git diff --check` pass.
- Existing BGM/boundary regression fixtures now explicitly test the active
  membership contract instead of expecting eligibility alone to authorize control.

Unverified / 待验证:

- Six HTTP suites (`test_admin`, `test_anon_boundary`, `test_bgm`, `test_control`,
  `test_exclusive_mute`, `test_multichannel`) were attempted against only
  127.0.0.1:49061. All are blocked by the sandbox's socket prohibition
  (`Operation not permitted`); a full eight-suite regression PASS is unverified.
- Real RoomService.SendData delivery, reliable packet reception and server-origin
  Participant semantics in LiveKit SDK 0.1.4: 待验证. The event handler signature
  compiles against the installed 0.1.4 SDK, but runtime delivery/authenticity has
  not been exercised with LiveKit.
- Windows audio/UI behavior: pause/resume, looping, 300 ms drift correction,
  30-second fallback, reconnect recovery, stale download handling and per-channel
  ducking require runtime validation. No latency claim is made.
- Deployment ffprobe availability and duration probing of production MP3/OGG
  assets are unverified; acceptance tests exercise real WAV probing locally.

No commit was created. No production service or database was accessed.
