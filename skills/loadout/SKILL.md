---
name: loadout
description: Inspect and run Windows startup profiles through the Loadout app's local HTTP API (Loadout was called Startup Profiles). Use when the user wants to list their startup profiles, see what an environment/context profile launches, run a profile (Work/Dev/School/Games/Chill/Everything), or review execution history/failed actions. Loadout must be running.
---

# Loadout agent skill

Loadout (the new name of Startup Profiles) runs a local-only HTTP API (bound to `127.0.0.1`)
exposing the user's context startup profiles, their actions, and execution history. Use it instead
of guessing which apps a context launches. An app can also request to be added to a profile via
`POST /api/register` (two-phase confirm, like delete - see [docs/INTEGRATION.md](../../docs/INTEGRATION.md)).

## 1. Discover the endpoint

When running, Loadout writes its URL to a discovery file. The default port is 8790. Read the new path
first, then the old one (deprecated, only written while `%APPDATA%\StartupProfiles` still exists):

- `%APPDATA%\Loadout\endpoint.json`
- `%APPDATA%\StartupProfiles\endpoint.json` (deprecated)

Do not trust a file just because it exists. It can be stale, and a shell started from a packaged app
(such as the Claude desktop app) can see an old private copy of `%APPDATA%`. Check that the file's
`pid` is a running Loadout (or StartupProfiles) process that started before `startedAt`; otherwise
ask Windows which port the process listens on:

```powershell
$names = 'Loadout', 'StartupProfiles'
$URL = $null
foreach ($file in "$env:APPDATA\Loadout\endpoint.json", "$env:APPDATA\StartupProfiles\endpoint.json") {
    if (-not (Test-Path $file)) { continue }
    $info = Get-Content $file -Raw | ConvertFrom-Json
    if (-not $info.pid -or -not $info.startedAt) { continue }
    $proc = Get-Process -Id $info.pid -ErrorAction SilentlyContinue
    if ($proc -and $names -contains $proc.ProcessName -and
        $proc.StartTime.ToUniversalTime() -le ([datetimeoffset]$info.startedAt).UtcDateTime.AddSeconds(2)) {
        $URL = $info.url; break
    }
}
if (-not $URL) {
    $proc = Get-Process -Name $names -ErrorAction SilentlyContinue | Select-Object -First 1
    $port = if ($proc) {
        (Get-NetTCPConnection -State Listen -OwningProcess $proc.Id -ErrorAction SilentlyContinue |
            Where-Object LocalAddress -eq '127.0.0.1' | Select-Object -First 1).LocalPort
    }
    $URL = if ($port) { "http://127.0.0.1:$port" } else { 'http://127.0.0.1:8790' }
}
Invoke-RestMethod "$URL/api/health"   # { status: "ok", version, pid, dataDirectory, profiles, baseActions }
```

If no Loadout or StartupProfiles process runs and the health call fails, the app is not running: tell
the user to start it rather than shelling out.

## 2. Operations

See [docs/API.md](../../docs/API.md) for the full endpoint table. Highlights:

- `GET /api/profiles` - list profiles (Work, Dev, School, Games, Chill, Everything, ...).
- `GET /api/profiles/{id}` - a profile's ordered actions.
- `POST /api/profiles/{id}/run` - run a profile now; returns the run with per-action results.
- `GET /api/base` - the base: actions that run before every profile with `includeBase` on (the
  default). Include them when describing what a profile launches.
- `GET /api/library` - the global library. An action with `libraryItemId` starts that item's current
  target and arguments, so look the item up rather than trusting the action's stored copy.
- `GET /api/history` - recent runs, newest first (`?take=`, default 50), with failed actions.
- `PUT /api/profiles/{id}`, `PUT /api/base`, `POST`/`PUT /api/library` - edit; send the whole object
  (see docs/API.md for the bodies).

Deleting a profile is two-phase: `DELETE /api/profiles/{id}` returns a `confirmToken`; resubmit as
`DELETE /api/profiles/{id}?confirmToken=<token>` to actually delete.

## 3. Safety

Running a profile launches real applications, scripts, and services. Confirm with the user before
`POST .../run`. Never skip the delete confirmation token by issuing and consuming it in one step
without showing the user the returned `summary` first.
