# Batch 8B verification

Implemented the admin wiring in `BATCH8B-ADMIN-WIRING.md` while retaining the
existing scene geometry and demo fixtures. No commits were made.

The self-contained Windows x64 publish is
`dist/batch8b-win-x64/VTR.exe`. Keep the complete directory together.

The live shell loads the complete role catalog and admin user/session directory.
Role create/update/delete, role-channel checkboxes, the role-member removal
button, checked grant/revoke menus, and channel create/edit/confirmed-delete now
call the control service and refresh authoritative state. Polling preserves
unsaved role/channel fields. Batch grants deduplicate account IDs across selected
sessions; matching callsigns remain separate selectable identities. Anonymous
sessions cannot receive account roles. Offline role members use their account
names when no live callsign is available.

Long live lists scroll within the existing rows: wheel over the role column,
role-channel checkboxes, role-member column, channel management table, channel
editor, or an open menu. Demo drawing commands are unchanged.

`vtr.cfg` stores per-function hand/trigger/grip bindings, temporary channel IDs,
proximity/debounce/announcement preferences, input/output device indices, cache
limit, and auto-login. VR edits save immediately and rebuild `InputMapping`;
rows without exactly one selected hand are omitted from disk with a message.
The temporary list stores only configured rows. Settings use the existing Save
and Cancel controls, and audio dropdowns enumerate real devices. Saved login
secrets continue to use current-user Windows DPAPI rather than cleartext config.

The server previously ignored channel `kind` in edit requests. The accompanying
`server/vtr_control.py` change accepts and validates it. Deploy that server change
to enable type changes against a running service. Changing the type of an
occupied channel returns 409 until its members leave; voice bindings must be
cleared before converting to broadcast.

Validation on this Linux host:

- Release win-x64 self-contained publish succeeded with no warnings/errors.
  Restore used the local package cache with `--ignore-failed-sources` because
  network access to NuGet is unavailable.
- `tools/AdminWiringCheck`: 81 checks passed. The production C# command handlers
  and `ControlClient` use a JSON-lines bridge into the actual Python ASGI routes,
  with an isolated SQLite database and mocked LiveKit transport. Covers role
  CRUD/channel persistence, polling drafts, duplicate callsigns, Ctrl/Shift
  selection, single-request batch grants/revokes, checked menus, anonymous grant
  rejection, callsign resolution, last-admin deletion/demotion and exact 409
  reasons, duplicate-role drafts, channel editor hydration/type/public saves,
  guest denial/admin bypass, granted-user reconnect, delete confirmation/cancel,
  refreshed deletion, overflow lists/menus, config restart persistence, all four
  mapping functions, temporary hold/release, invalid-hand omission and removal.
- `tools/SessionWiringCheck`: 137 checks passed.
- `tools/ClientStateCheck`: 41 checks passed.
- `tools/UiLayoutCheck`: 149,229 assertions passed.
- Python role suite: 23 tests passed; relationship suite: 9 tests passed.
- `tools/ScenePreview` and the portable rasterizer generated all 18 scenes under
  `dist/batch8b-renders`. Every command stream equals its checked-in baseline;
  every PNG is pixel-identical to `docs/prototype-renders`.
- `git diff --check` passed.

Native Windows startup, device selection/playback, DPAPI, SteamVR input, native
GDI rendering, idle memory, and remote service/media acceptance remain unverified
on this Linux host. The route checks do not contact the running control service
or exercise real media transport. This batch persists and reconstructs VR
bindings; it does not add the SteamVR sampling/media integration deferred by 8A.

Reproduce from the repository root (use the installed .NET 10 SDK):

```sh
DOTNET_CLI_HOME=/tmp/vtr-prototype-dotnet NUGET_PACKAGES=/root/.nuget/packages \
  /root/.dotnet/dotnet run --project tools/AdminWiringCheck -c Release -p:NuGetAudit=false
PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s server -p test_roles.py
PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s server -p test_relations.py
DOTNET_CLI_HOME=/tmp/vtr-prototype-dotnet NUGET_PACKAGES=/root/.nuget/packages \
  /root/.dotnet/dotnet publish src/VTR/VTR.csproj -c Release -r win-x64 \
  --self-contained true -o dist/batch8b-win-x64 -p:NuGetAudit=false --ignore-failed-sources
```
