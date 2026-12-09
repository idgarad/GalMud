# GalMud server

ASP.NET Core (.NET 8) game server. Design: [docs/architecture.md](../docs/architecture.md). Current scope: [docs/work.md](../docs/work.md).

## Run

Requires the .NET 8 SDK and a PostgreSQL server. Pass the connection string through the environment; never commit it.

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
