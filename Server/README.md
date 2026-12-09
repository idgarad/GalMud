# GalMud server

ASP.NET Core (.NET 8) game server. Design: [docs/architecture.md](../docs/architecture.md). Current scope: [docs/work.md](../docs/work.md).

## Run

The easy way, from the repo root (needs Docker; the script starts Docker Desktop if it is installed but not running):

```powershell
.\launchserver.ps1                      # Development server in this terminal; Ctrl+C stops it
.\launchserver.ps1 -Environment Test -Background
.\launchserver.ps1 -Status              # every environment
.\launchserver.ps1 -Stop [-Database]    # stop the server (and its database container)
.\launchserver.ps1 -ResetDatabase       # delete the environment's database and data (asks first)
```

| Environment | Server | Database container | Database port |
|---|---|---|---|
| Development (default) | `ws://127.0.0.1:5200/ws` | `galmud-dev` | 55432 |
| Test | `ws://127.0.0.1:5201/ws` | `galmud-test` | 55433 |

Each environment has its own database (a PostgreSQL container with a Docker volume), so they can run side by side. The script creates the database on first use with a random password, which stays in the container's settings and is passed to the server process only. Starting a server first stops any server from this repo still running in the same environment. Background logs go to `Reports/logs/`. Production is not offered: it needs a deployment design that does not exist yet. Details: `Get-Help .\launchserver.ps1 -Full`.

### Test users

Development and Test servers create **`TestUser1` to `TestUser10`** on startup, if missing, each with its own home system and tutorial ship. They share the password **`galmud-test`** (`GalMud:TestUsers` in `appsettings.Development.json` and `appsettings.Test.json`). That password is public, so the server refuses to start if test users are enabled in any other environment. If you registered one of these names yourself before they existed, it keeps your password.

A user may be connected from several clients at once. Each client gets its own replies; the clients do not yet share state such as `LIST` numbers (the console model is a later increment).

By hand: requires the .NET 8 SDK (or later) and a PostgreSQL server. Pass the connection string through the environment; never commit it.

```powershell
$env:ConnectionStrings__GalMud = "Host=127.0.0.1;Port=5432;Username=galmud;Password=…;Database=galmud"
dotnet run --project Server/GalMud.Server
```

The server listens on `http://127.0.0.1:5200` (loopback only; there is no TLS yet). It applies the database schema on startup, and applying it again is safe.

## Test

Requires Docker to be running. The tests start and remove their own PostgreSQL container.

```powershell
dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=galmud" --results-directory Reports
```

## Protocol

Connect a WebSocket to `/ws`. Each text message is one command, and each command gets exactly one JSON reply. Command words are case-insensitive. Quotes group words (`'The Dragon'`). Commands are limited to 4 KB.

| Command | Reply (when `ok` is true) |
|---|---|
| `REGISTER <name> <password>` | `account`. Creates the account, its home system and its tutorial ship. |
| `LOGON <name> <password> [SHIP <id>]` | `ship`. Connects to the last ship, or to the ship given if the account owns it. |
| `WHERE` | `ship`, `fix` (own position: `system`, `frame`, `km`, `velocityKmS`, `state`), and `objects` (the 5 nearest Channel 1 objects) |
| `LIST [CHANNEL <n>]` | `channel`, `objects` (all objects on the channel, nearest first). Defaults to channel 1. Channel 0 is refused. |
| `SCAN [PASSIVE]` | `mode` (`passive`), `maxRangeKm` (100), `contacts` (every other ship within range, nearest first). |

Each object has these fields: `index` (a short reference, stable for the session), `id`, `source` (`ch1`), `kind`, `name` (`null` if unknown), `rangeKm`, `bearing` and `pitch` (degrees, measured against the system grid).

A scan contact carries presence and geometry only: `index`, `id` (an opaque `contact:<n>` reference, stable for the session, that never encodes which ship it is), `source` (`scan:passive`), `rangeKm`, `bearing` and `pitch`. It has no name, kind or hull. A scan contact is not yet linked to the same object's Channel 1 entry, so the derelict appears both as a beacon in `LIST` and as a contact in `SCAN`.

An error looks like `{"cmd": "...", "ok": false, "error": {"code": "...", "message": "..."}}`. The codes are `invalid_arguments`, `name_taken`, `logon_failed`, `ship_not_available`, `not_logged_on`, `channel_restricted`, `unknown_channel` and `unknown_command`.
