# Work authority

## INC-001 · Logon, WHERE, LIST

**Status:** VERIFIED (not yet accepted). Authorized by the project lead on 2026-12-08.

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
