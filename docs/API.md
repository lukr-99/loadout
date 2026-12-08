# Loadout local API

> Implemented (Milestone 3); `POST /api/register` landed with Milestone 5.

The configuration UI and any local agent talk to a **loopback-only** HTTP server bound to
`127.0.0.1` (mirroring Treeline). There is no authentication: anything running as the same user on
this PC can call it.

## Port

The default port is **8790**. Change it with `"port": "<n>"` in `%APPDATA%\Loadout\config.json` (the
script installer's `-Port <n>` writes that), or for one run with `Loadout.exe --port <n>`.

## Discovery file

When the app has started its API, it writes a discovery file. It deletes the file when it exits
(only if the file still names its own process):

- `%APPDATA%\Loadout\endpoint.json`
- Deprecated: `%APPDATA%\StartupProfiles\endpoint.json`, the path of the app's old name (Startup
  Profiles). For one transition period the app writes the same file there too, as long as that folder
  exists, so existing agents and skills keep working. The old path will be dropped in a later release.

```json
{ "url": "http://127.0.0.1:8790", "port": 8790, "pid": 5896, "version": "0.3.0.0", "startedAt": "2026-12-08T09:36:26.56+00:00" }
```

A file can be stale: the app crashed, or the file was written by a copy that ran somewhere else. Treat
it as live only when all of these hold:

1. A process with id `pid` exists, and its name is `Loadout` (or `StartupProfiles`, the old name).
2. That process started no later than `startedAt` (otherwise the pid was reused).
3. `GET <url>/api/health` answers with `"status": "ok"`, and if it returns a `pid` (0.3.0 and later),
   that `pid` matches.

Read the new path first, then the old one. If neither is live, find the port from the process instead
(`Get-NetTCPConnection -State Listen -OwningProcess (Get-Process Loadout).Id`), or try the default port.
The skill in `skills/loadout` does exactly this.

> **Packaged apps see a private copy.** A process started from an MSIX-packaged app (for example an
> agent shell inside the Claude desktop app) sees its own copy of `%APPDATA%`. If a dev build ever ran
> inside that package, its `endpoint.json` hides the real one from every later process in the package,
> so the pid check above matters. See `docs/pitfalls.md`.

## Bodies

All request and response bodies are JSON, camelCase, with enums as camelCase strings and durations as
`"hh:mm:ss"` strings. Operation endpoints return `{ "ok": bool, "output": string?, "error": string? }`;
a request the API rejects gets 400 (or 409 for a profile id that exists) with the same shape and an
`error`. An unknown id gets 404 with no body.

## Endpoints

| Method | Path | Description |
| --- | --- | --- |
| GET | `/api/health` | `{ status, version, pid, dataDirectory, profiles, baseActions }`. |
| GET | `/api/base` | The base: `{ actions: [...] }`, run before every profile with `includeBase` on. |
| PUT | `/api/base` | Replace the base (body `{ actions: [...] }`). |
| POST | `/api/base/run` | Run only the base now, record history (as profile id `base`), return the run. |
| GET | `/api/library` | The global library: startable items (`id, name, type, target, arguments, runAsAdmin`). |
| POST | `/api/library` | Add an item; its `id` is derived from `name` (400 without a name and target). |
| PUT | `/api/library/{id}` | Create or replace the item with this id (400 without a name and target); linked actions start the new values. |
| DELETE | `/api/library/{id}` | Delete an item (two-phase confirm); actions linked to it become standalone copies. |
| GET | `/api/profiles` | All profiles as summaries (id, name, icon, action count, includeBase). |
| GET | `/api/profiles/{id}` | One full profile including its actions (404 if unknown). |
| POST | `/api/profiles` | Create a profile (body is a full profile; 400 without an id and name, 409 if the id exists). |
| PUT | `/api/profiles/{id}` | Create or replace the profile with this id (the body's `id` is ignored; 400 without a name). |
| DELETE | `/api/profiles/{id}` | Delete a profile (two-phase confirm, see below). |
| POST | `/api/profiles/{id}/run` | Execute a profile now, record history, return the run. |
| GET | `/api/history` | Recent execution runs, newest first (`?take=`, default 50). |
| POST | `/api/register` | Request that an app be added to profiles and/or the base (two-phase confirm; see INTEGRATION.md). |

A **profile** (what `GET /api/profiles/{id}` returns and `POST`/`PUT` take):

```json
{
  "id": "work",
  "name": "Work",
  "icon": "work",
  "includeBase": true,
  "actions": [
    {
      "type": "launchApp",
      "target": "C:\\Program Files\\App\\app.exe",
      "arguments": "--minimized",
      "delay": "00:00:00",
      "runAsAdmin": false,
      "failureBehaviour": "continue",
      "retryCount": 1,
      "libraryItemId": "app"
    }
  ]
}
```

- `type`: `launchApp`, `openUrl`, `openFile`, `openFolder`, `runScript`, `killProcess`, `delay`
  (`startService` and `startVpn` are accepted but have no handler yet, so they fail when run).
- `failureBehaviour`: `continue` (default), `stop`, or `retry` (tries again up to `retryCount` times).
- Only `type` is required in an action; `id` and `name` are required in a profile. A missing
  `includeBase` means `true`. A profile also carries `startupBehaviour` and `conditions`, which are
  stored but not used yet.

The **base** is `{ "actions": [ ... ] }` with the same action shape. A **library item** is
`{ "id", "name", "type", "target", "arguments", "runAsAdmin" }`.

A **run** (from the run endpoints and `GET /api/history`):

```json
{
  "profileId": "work",
  "profileName": "Work",
  "startedAt": "2026-12-08T09:37:14.89+00:00",
  "duration": "00:00:00.1535820",
  "succeeded": true,
  "actions": [
    { "index": 0, "type": "launchApp", "target": "C:\\Apps\\app.exe", "success": true,
      "output": "Started ...", "attempts": 1, "startedAt": "...", "duration": "..." }
  ]
}
```

A failed action has `"success": false` and an `error` instead of `output`.

The **base** is not a profile: it has no id, name, or launcher tile, only actions. Running a profile
(`POST /api/profiles/{id}/run`, the launcher, the tray, or the config window) runs the base actions
first, as part of the same run, unless the profile has `"includeBase": false`. Profiles without the
field include the base.

An action with `"libraryItemId"` links to a **library item**: when it runs, the item supplies `type`,
`target`, `arguments`, and `runAsAdmin` (its own `delay`, `failureBehaviour`, and `retryCount` still
apply). The action's own values are the last-saved copy and are used if the item has been deleted.

Deleting a profile follows a single-use, server-issued confirmation token. `DELETE /api/profiles/{id}`
without a token returns `{ required: true, confirmToken, summary }`; resubmit as
`DELETE /api/profiles/{id}?confirmToken=<token>` to actually delete. The token is bound to the exact
action, single-use, and expires quickly, so an agent cannot skip the prompt.

## Registration

`POST /api/register` lets a local agent or app request that an application be added to one or more
profiles, to the base, or to neither. Loadout owns the decision, so it uses the same two-phase
confirmation as delete: an app is never added silently.

Request body:

```json
{
  "appId": "com.example.app",
  "name": "Example App",
  "target": "C:\\Apps\\example.exe",
  "arguments": "--fast",
  "icon": "C:\\Apps\\example.ico",
  "publisher": "Example Inc",
  "suggestedProfile": "dev",
  "supportsMinimized": true,
  "profileIds": ["dev", "games"],
  "includeBase": false
}
```

`appId`, `name`, and `target` are required; `suggestedProfile` is a hint only and is not applied on its
own. `profileIds` and `includeBase` say where the app should land - an empty `profileIds` with
`includeBase: false` is the "just recognize" case, which only keeps the app in the library. The first
call returns `{ required: true, confirmToken, summary }` with a human-readable summary of the change and
adds nothing. Resubmit the **same body** as `POST /api/register?confirmToken=<token>` to apply it; the
response is `{ ok: true, outcome, output }`, where `outcome` carries `addedTo`, `alreadyPresentIn`,
`unknownProfileIds`, `libraryItemId`, `addedToLibrary`, `addedToBase`, and `alreadyInBase`, and `output`
says the same in one line. The token is bound to the app and the exact destinations (profiles *and* the
base flag), is single-use, and expires quickly, so it cannot be replayed against a different app or a
different destination set.

Every registration goes through the library: the app is kept as a library item (reusing the item that
already starts the same thing), and each action added links to it via `libraryItemId`. Adding the same
target to the same destination twice is idempotent (reported as "already in"), and a profile that
includes the base is skipped when the base already starts the app, so it never launches twice.
