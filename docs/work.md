# Work authority

## INC-002 · Passive SCAN

**Status:** ACCEPTED by the project lead on 2026-12-09, on a passing user acceptance test (below). Authorized by the project lead on 2026-12-09.

**User acceptance test (2026-12-09).** The project lead ran a manual test against the real server (127.0.0.1:5200, fresh postgres:16-alpine) through a temporary raw console, a stopgap script outside the repo, not the reference client. The sequence was REGISTER TESTUSER1, LOGON, WHERE, LIST, SCAN. Result: **PASS** ("looks good and passes"). This meets the MVP definition in product.md on the server side. Afterwards the server and container were stopped and checked gone.

**Result (2026-12-09)**
- Code: `Protocol/GameSession.cs` (SCAN), `World/WorldStore.cs` (`GetPassiveContactsAsync`), `World/Sensors.cs` (range constant). Tests: [Server/GalMud.Server.Tests/Inc002Tests.cs](../Server/GalMud.Server.Tests/Inc002Tests.cs). The INC-001 tests' shared helpers moved to `Infrastructure/GameTestBase.cs` with no change in behaviour.
- **Before implementation:** `dotnet test Server/GalMud.sln`. The 5 new tests failed, each because the server answered `unknown_command`, and the 23 INC-001 tests passed after the helper move.
- **After implementation:** `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc002" --results-directory Reports`. **28 passed, 0 failed, 0 skipped.** `dotnet build --no-incremental`: 0 warnings. Results file: `Reports/inc002_net8.0_20261209114347.trx` (local, git-ignored).
- One test check was replaced during review. T17 compared the contact ID to the derelict's row ID, which could match by coincidence in a fresh database. T19 now shows instead that two accounts' different derelicts get the same session-scoped contact ID. A second review fix numbers new contacts nearest first instead of in database row order. The smoke test ran before that change; the change only affects how several new contacts are numbered. The full suite passed after it, but no test checks that numbering order.
- **Smoke test on the real host:** the INC-001 procedure (Kestrel on 127.0.0.1:5200, real postgres:16-alpine, .NET `ClientWebSocket`) with `SCAN` and `SCAN DIRECTIONAL` added. `SCAN` returned one contact, `contact:1` at `rangeKm: 20`, source `scan:passive`, with no name or kind. `SCAN DIRECTIONAL` was refused with `invalid_arguments`. Afterwards no server process, listener or container remained.

**Limitations**
- The INC-001 limitations still apply (in-memory test host, centre-to-centre ranges, grid-relative bearings, static bodies, no TLS).
- A scan contact is not linked to the same object's Channel 1 entry: the derelict has one index as a beacon and another as a contact.
- Every ship is treated as emitting, because running dark does not exist yet. The 100 km range is one constant for every ship, not per hull or sensor.

**Outcome.** A logged-on player can run a passive scan and find the derelict near the spawn point as an unidentified contact. Together with INC-001 this meets the server side of the MVP definition in [product.md](product.md) ("create a user, connect to the ship, scan and find the derelict").

**Acceptance criteria**
1. `SCAN` (also `SCAN PASSIVE`) returns every other ship in the observer's system within the passive range of **100 km** (working assumption, product.md, Sensing). A ship at exactly 100 km is included.
2. Passive scanning detects emitting ships. Running dark does not exist yet, so every ship currently counts as emitting (decided 2026-12-09).
3. Each contact gives only presence and geometry: a session index, an opaque contact ID, source `scan:passive`, range, bearing and pitch. It gives no name, kind, hull or database ID.
4. A contact keeps its index and ID across repeated scans in the same session.
5. The observer's own ship, and ships in other systems, are never reported.
6. `SCAN` before logon is refused with `not_logged_on`. Other arguments are refused with `invalid_arguments`.
7. INC-001 tests still pass.

**Excluded.** Directional scan, LIDAR, running dark, correlating a scan contact with its Channel 1 beacon, fixed bodies in scan results, movement, client UI.

**Stop condition.** All tests pass, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T17 | 1, 3 | SCAN after registering | ok, mode `passive`. Exactly 1 contact: the derelict at 20 km (±0.001), source `scan:passive`. No name, kind or hull fields; the ID has the form `contact:<n>` |
| T18 | 1 | Ships added at exactly 100 km and at 100.001 km | The one at 100 km is reported; the one beyond is not |
| T19 | 5 | Two accounts (their ships share coordinates in separate systems) | Each sees only its own derelict. The two contacts have the same ID although the derelicts' row IDs differ, so the ID does not encode the ship |
| T20 | 4 | SCAN twice, and SCAN PASSIVE | Same contact ID and index each time |
| T21 | 6 | SCAN before logon; `SCAN FOO`; `SCAN PASSIVE X` | `not_logged_on`; `invalid_arguments` twice |

## INC-001 · Logon, WHERE, LIST

**Status:** ACCEPTED by the project lead on 2026-12-09, on the passing user acceptance test recorded under INC-002. Authorized by the project lead on 2026-12-08.

**Result (2026-12-08)**
- Server: [Server/GalMud.Server](../Server/GalMud.Server). Tests: [Server/GalMud.Server.Tests/Inc001Tests.cs](../Server/GalMud.Server.Tests/Inc001Tests.cs). Running it and the protocol: [Server/README.md](../Server/README.md).
- **Before implementation:** `dotnet test Server/GalMud.sln` against a stub server that answered every command with `unknown_command`. 23 of 23 failed, each for the expected reason. This shows the test harness (Postgres container, WebSocket path, assertions) can detect failures.
- **After implementation:** `dotnet test Server/GalMud.sln --logger "trx;…" --results-directory Reports`. **23 passed, 0 failed, 0 skipped.** No build warnings. Results file: `Reports/inc001-20261208T215233.trx` (local, git-ignored).
- **Smoke test on the real host:** a Kestrel server on 127.0.0.1:5200 with a real postgres:16-alpine container and a .NET `ClientWebSocket` client. The sequence was REGISTER, LOGON, WHERE, LIST, LIST CHANNEL 0. All replies were as expected; for example, the beacon was at `rangeKm: 20` with `name: null`, and Channel 0 was refused with `channel_restricted`. Afterwards no server process, listener or container remained. This was a one-off manual check; its script was not kept in the repo.

**Limitations**
- The automated tests run the server in ASP.NET Core's in-memory TestServer, not on a real socket. The real socket was checked only by the smoke test above.
- Ranges are measured between centres, not to surfaces. Bearing and pitch are measured against the system grid, not the ship's heading (ship orientation is not modelled yet).
- Bodies do not move. Home template distances are placeholders (see `World/HomeTemplate.cs`).
- There is no TLS. Passwords travel in the clear over WebSocket, so the server binds to loopback only by default. No rate limiting.
- The `beacon:<id>` reference contains the database row ID of the derelict ship.

**Outcome.** A player can register, log on over WebSocket to their tutorial ship in their own home system, and ask where they are and what is on Channel 1. All responses are JSON.

**Acceptance criteria**
1. PostgreSQL schema for accounts, home campaigns, systems, fixed bodies and ships. It is applied on startup, and applying it again is safe.
2. Registering an account creates, in one transaction, its home system from the template: 1 star, 1 terran planet, 1 moon, 1 station orbiting the moon, 2 linked gates, and a derelict with a distress beacon on Channel 1 and a broken transponder. It also creates a tutorial ship spawned 20 km from the derelict.
3. Logon over WebSocket connects to the account's last ship, or to a ship named at logon if the account owns it.
4. `WHERE` returns the ship's own fix (source `own`) and the nearest Channel 1 objects with range, bearing and pitch.
5. `LIST [CHANNEL n]` returns Channel 1 objects with indexes for the session. It defaults to Channel 1. The derelict appears as a beacon and its hull type is not revealed.
6. Channel 0 data never reaches a client. `LIST CHANNEL 0` is refused.
7. Automated tests against a throwaway PostgreSQL database cover the cases below and pass.

**Excluded.** Movement, orbits, scans, gates in use, docking, client UI, player-defined channels, TLS and deployment.

**Stop condition.** All tests pass, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T01 | 2 | Register a new account | ok. In the database: 1 home campaign, 1 system, 6 fixed bodies (star, planet, moon, station, 2 gates), the gates linked to each other, 1 tutorial ship owned by the account, 1 derelict with no owner |
| T02 | 2 | Register a name that is already taken (any letter case) | Error `name_taken`. The database still has exactly 1 home system for that name |
| T03 | 2 | Register with a missing or invalid name or password | Error `invalid_arguments`. Nothing created |
| T04 | 3 | Log on with a wrong password, or an unknown account | Error `logon_failed` (the same code for both). Session not logged on |
| T05 | 3 | Send WHERE or LIST before logging on | Error `not_logged_on` |
| T06 | 3 | Log on, disconnect, log on again | Same ship both times (the last ship) |
| T07 | 3 | `LOGON … SHIP <id>` naming another account's ship | Error `ship_not_available`. The last ship is unchanged |
| T08 | 4 | WHERE after registering | Fix source `own`, system matches the home system, position matches the spawn point, state `undocked`. The nearest objects include the beacon at range 20 km (±0.001) |
| T09 | 5 | LIST, then LIST CHANNEL 1 | Same set: star, planet, moon, station, 2 gates, 1 beacon. Each object has an index. The beacon has kind `beacon`, and its name and hull are not given |
| T10 | 5 | LIST twice in one session | Each object keeps the same index |
| T11 | 6 | LIST CHANNEL 0 | Error `channel_restricted`. No objects returned |
| T12 | 5 | LIST CHANNEL 7, and LIST CHANNEL x | Errors `unknown_channel` and `invalid_arguments` |
| T13 | 2 | Two accounts | Each one's LIST holds only its own home system's objects |
| T14 | 1 | Apply the schema twice (start the app twice on one database) | No error. Data is kept |
| T15 | 2 | Password storage | The stored hash does not contain the password bytes. Logon with the correct password succeeds |
| T16 | — | An unknown command | Error `unknown_command`. The session stays usable |
