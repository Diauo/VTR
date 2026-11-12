# Batch 8A verification

Implemented the control-service wiring without changing the prototype geometry.
`DemoState` supplies offline fixtures; the normal executable uses `AppState` and
`SessionController`. Existing ControlClient public signatures remain intact.
`MembersAsync` retains its existing `List<ControlClient.Member>` return type.

The published, self-contained Windows x64 application is at
`dist/batch8a-win-x64/VTR.exe`; keep the complete published directory together.

Validation on this Linux host:

- Release build and win-x64 publish succeeded with zero warnings and zero errors.
- `tools/SessionWiringCheck`: 137 assertions passed. Includes cold shell drawing,
  all three login payloads, error classification, role/permission fields, denied
  actions issuing zero HTTP requests, grey/locked rows, disabled context entries,
  join/select/leave recipes, speaking status, polling cadence, broadcast
  exclusivity, reconnect overlay, capped 1/2/4/8/15-second backoff, valid-session
  restoration, expired-session reauthentication, permission revocation and logout.
- `tools/ClientStateCheck`: all 41 existing assertions passed.
- `tools/UiLayoutCheck`: all 149,229 existing assertions passed.
- `tools/ScenePreview`: all 18 demo scenes generated. Their complete drawing
  command streams are identical to the checked-in `docs/prototype-renders/*.json`.
- `git diff --check` passed. No commits were made.

Native Windows startup and the <=120 MB idle private working set requirement are
**not verified**. Launching the executable here exits with code 2:
`run-detectors: unable to find an interpreter`. No Windows device is online.
Loopback HTTP checks against ports 49061 and 49060 are also blocked by the sandbox
with `Operation not permitted`; live service/media acceptance remains pending.
These limitations do not count as successful native or live-service acceptance.

On Windows, run:

```powershell
pwsh -File tools/Verify-Batch8A.ps1 -SkipPublish
```

This checks a responsive application window for 10 seconds, new crash diagnostics,
stderr, idle private working set, and native rendering of all 12 demo screens.
Results are written under `dist/batch8a-win-x64/verification`.

The normal application and `--render ... api --screen lobby` default to
`http://127.0.0.1:49061`. Override with `VTR_CONTROL_URL`. API rendering logs in
anonymously by default; `VTR_CALLSIGN`, `VTR_TOKEN`, or
`VTR_USERNAME`/`VTR_PASSWORD` supply another identity. The temporary render session
is released afterward. Demo rendering never contacts the service or starts audio.

Management editing, role editing, BGM and VR integration remain outside Batch 8A.
The live footer shows real manual PTT/microphone state and `—` for unavailable
BGM, cache and SteamVR sources.
