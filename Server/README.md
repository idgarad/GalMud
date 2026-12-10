# GalMud server

ASP.NET Core (.NET 8) game server. Design: [docs/architecture.md](../docs/architecture.md). Current scope: [docs/work.md](../docs/work.md).

## Run

The easy way, from the repo root (needs Docker; the script starts Docker Desktop if it is installed but not running):

```powershell
.\launchserver.ps1                      # Development server in this terminal; Ctrl+C stops it
.\launchserver.ps1 -Environment Test -Background
.\launchserver.ps1 -Status              # every environment
.\launchserver.ps1 -Stop [-Database]    # stop the server (and its database container); this kills the process, so prefer Ctrl+C for a clean stop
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

**To run the regression suite and get a report**, from the repository root:

```powershell
.\regression.ps1          # both suites, about 2 minutes
.\regression.ps1 -Live    # ...and the live checks below, on a Test server it starts and stops (about 12 minutes more)
```

It writes `Reports/regression/<timestamp>/report.md`, with the TRX files and logs beside it. The report gives the commit tested, each suite's totals, every failure with its message, which tests cover each command and whether they passed, and each live check's result. It exits 1 unless everything it ran passed. `-Filter` passes a `dotnet test --filter`. It builds Release by default, so a running server doesn't block it. A Test server that is already running is used and left running.

By hand:

```powershell
dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=galmud" --results-directory Reports
```

This is the regression suite: run it after every change. Each test that talks to the server registers a new account, so it plays on its own fresh home system. If a server you started from this checkout is running, it locks the Debug build: add `-c Release`.

**Every command is covered** (INC-018). `Inc018CommandTests` has one test per MAN page that runs each command and produces the errors the page documents. Each test marks what it covers with `[Covers("<command>", "<error>", ...)]`. The guard T95 fails, naming what is missing, if a command or a documented error has no mark, or if a mark names an error its page does not list. So a new command, or a new error on a page, needs a test before the suite passes. Run just these with `--filter "FullyQualifiedName~Inc018"`. Errors no command can produce yet are listed, with the reason, in `Inc018GuardTests.Unreachable`.

**Live checks** fly real scenarios on a running server, in real time, as a built-in test user. They are in `tests/live/` and write logs to `Reports/live/`. They refuse any server not on this machine, because the test password is public.

```powershell
.\launchserver.ps1 -Environment Test -Background
.\tests\live\warp-tour.ps1            # WARPTO AT 0m to every body in turn, about 10 minutes
.\launchserver.ps1 -Environment Test -Stop -Database
```

## Protocol

Connect a WebSocket to `/ws`. Each text message is one command, and each command gets exactly one JSON reply. Command words are case-insensitive. Quotes group words (`'The Dragon'`). Commands are limited to 4 KB. When the server stops (Ctrl+C, or the host shutting down), every connection is closed with status 1001 "going away" and the reason `Server shutting down.`; a client that does not answer the close within 2 s is cut off. Each player's system is released and saved as on a normal disconnect (INC-013).

| Command | Reply (when `ok` is true) |
|---|---|
| `REGISTER <name> <password>` | `account`. Creates the account, its home system and its tutorial ship. |
| `LOGON <name> <password> [SHIP <id>]` | `ship`. Connects to the last ship, or to the ship given if the account owns it. |
| `WHERE` | `ship`, `fix` (own position: `system`, `frame`, `km`, `velocityKmS`, `state`), and `objects` (the 5 nearest Channel 1 objects) |
| `LIST [CHANNEL <n>]` | `channel`, `objects` (all objects on the channel, nearest first). Defaults to channel 1. Channel 0 is refused. |
| `SCAN [PASSIVE]` | `mode` (`passive`), `maxRangeKm` (100), `contacts` (every other ship within range, nearest first). |
| `ORBIT <target> ATDISTANCE <distance> [SPEED <m/s> \| MAX]`, `ORBIT <target> ATSPEED <m/s> \| MAX` | An order (see below). A coverage orbit: the orbit plane keeps shifting, so over several orbits the ship passes over every side of the target. `AT` is short for `ATDISTANCE`. `ATSPEED` orbits at the radius where that speed is the hull's default orbit speed (centre radius v² / (0.5 × acceleration)), never inside the safe radius; the reply's `notes` has `orbit_radius_from_speed`, and `radiusKm` is the radius beyond the safe radius. |
| `APPROACH <target> [WITHIN <distance>]` | An order. Closes to the range and keeps it. Without `WITHIN`, stops 1 km beyond the target's safe radius. |
| `KEEP RANGE <target> <distance>` | An order. Moves to the range, in or out, and keeps it. |
| `GOTO <target> [R <distance>]`, `GOTO B<deg> P<deg> R<distance>`, `GOTO <x> <y> <z>` | An order. Flies to a point and stays there: off a target (on the ship's side), at a bearing, pitch and range from the ship, or at grid coordinates in km. The point is fixed when the order is given. |
| `HOLD` | An order. Keeps station where the order takes effect. |
| `ALL STOP` | An order. Comes to rest on the positional thrusters (from top speed, about 10 minutes). |
| `EMERGENCY STOP` | An order that takes effect at once at any alert (no `ENGAGE`). Comes to rest, flipping and burning the main drive if the thrusters are not enough. Reported as `emergency_stop`. |
| `SPEED <m/s> [OVERRIDE]`, `SPEED MAX [OVERRIDE]` | Changes the active order's speed. Above the hull's top speed it is capped unless `OVERRIDE` is given (up to 3 times top speed, with hull stress). `MAX` is the fastest the order allows (see MIN and MAX below). |
| `ENGAGE`, `ACCEPT`, `CONFIRM` | `status: "engaged"`, `order`. Carries out the pending order, from any of the player's connections. |
| `WARPTO <target> [AT <km>]`, `WARPTO <x> <y> <z>`, `WARPTO B<deg> P<deg> R<distance>` | An order: an H-Space transit (see below). Drops out 1 km beyond the target's safe radius, or `<distance>` beyond it, on the side facing the ship. A bookmark or a point (grid km, or a bearing, pitch and range from the ship) has no safe radius: the ship drops out on it, or `AT` short of it. Every order reply carries `messages`: what the nav computer says about each note. |
| `ALIGN TO <target>`, `ALIGN TO <x> <y> <z>`, `ALIGN TO B<deg> P<deg> R<distance>` | An order (INC-014): turn the nose onto the line toward the target (fixed when the order takes effect) and accelerate along it at the order speed, phase `aligning`, then `aligned` once within 5° (what WARPTO needs to enter). No EX is spun up and no charge used; a later WARPTO still spins up. The order reports the line's `bearing` and `pitch`. |
| `BOOKMARK <name> [B<deg> P<deg> R<distance>]`, `BOOKMARKS`, `UNBOOKMARK <bookmark>` | Bookmarks (INC-014): points in a system, private to the account and usable from any of its ships. `BOOKMARK` saves the ship's position, or the point at a bearing and range from it, and replies with the `bookmark` (`index`, `id` `bookmark:N`, `name`, `km`, `rangeKm`, `bearing`, `pitch`). `BOOKMARKS` lists the account's bookmarks in the current system, nearest first. A name is 1 to 32 letters, digits, `-`, `_` or `.`, starting with a letter, unique per system ignoring case; at most 100 per account. WARPTO, GOTO and ALIGN TO take a bookmark by index, id or name (a name is looked up on Channel 1 first); ORBIT, APPROACH and KEEP RANGE refuse one with `invalid_target`. |
| `ALERT [GREEN\|YELLOW\|RED]` | `alert`. Without an argument, reports it. |
| `COURSE` | `alert`, `order`, `pending` (`verb`, `order`, `expiresInS`), `phase`, `speedMs`, `velocityKmS`, `facing`, `cas` (`engaged`, `warnings`), `flipAndBurn`, `hullStress`, `warp` (null, or `destination`, `phase` (`aligning` or `in_transit`), `spinupLeftS`, `aligned`, `transitLeftS`), `exCharges` (`ready`, `total`, `nextReadyInS`), `orders` (the last 10 orders that took effect, newest first: `verb`, `order`, `agoS`, `active`) (INC-021). The history is saved with the ship, so a pilot who reconnects after a freeze sees it, and `agoS` counts real time, the frozen time included (INC-022). |
| `CHANNELS` | `channels`: the channels this connection may subscribe to (INC-023), each with `name`, `aliases`, `summary`, `type`, `owner`, `rateHz`, `ttlS` and `subscribed`. |
| `SUBSCRIBE <channel>` | `channel` (its name), `channels` (all channels this connection now receives). Takes a name or a stock alias (`1` and `channel1` are `ch1`). Starts pushing the channel's entries to this connection, beginning with the newest one still held. |
| `UNSUBSCRIBE <channel>` | `channel`, `channels`. Stops them. |

**Channels** ([ADR 006](../docs/architecture.md), INC-023) are streams of JSON entries. A source method publishes each channel's entries at its own rate; every entry is kept in memory until its time to live runs out, and samples are written to the `channel_archive` table so events can be reconstructed later. A channel has an owner: the ship's channels belong to `ship:<id>`, and the server-only `positions` channel (Channel 0: every ship's true position and velocity, published once a second for each running system) belongs to `system:<id>`; subscribing to it gives `channel_restricted`. A connection receives the entries of the channels it subscribed to, between replies, in time order. Every subscriber of a channel gets the same entries. Clients may keep any entries they receive for as long as they like.

Every entry has the same envelope, and never `cmd`, which is how a client tells it from a reply:

| Field | Meaning |
|---|---|
| `channel` | The channel's name. |
| `owner` | Who owns this instance of the channel: `ship:<id>` or `system:<id>`. |
| `seq` | 1, 2, 3, … for each instance; a gap means entries were missed or had expired. |
| `utc` | When the entry was published (ISO 8601, UTC). |
| `ttlS` | How long the server keeps it in memory, in seconds. |
| `type` | The kind of entry, naming its definition: `nav.course`, `grid.local`, `ch1.system`, `positions.truth`. |
| `source` | The object it is about or from (the ship, for the stock channels). |
| `data` | The channel's own fields, below. Read them tolerantly: take what you know, and treat a missing field as not available. |

| Channel | Rate, TTL | `data` |
|---|---|---|
| `nav` | 5 a second, 10 s | `time` (simulated seconds), `km` (own grid position), and the `COURSE` fields. Published only while the ship is active. |
| `grid` | 5 a second, 10 s | `objects`: every Channel 1 object and every passive contact within sensor range, with `id`, `source`, `kind`, `name`, `rangeKm`, `bearing`, `pitch`, `relKm` (`[x, y, z]` from the ship) and `closingMs` (positive when closing). Contacts carry the ship's `contact:<n>` references. There are no `LIST` indexes: they belong to one connection. |
| `ch1` (aliases `1`, `channel1`) | once a second, 30 s | Channel 1 for the whole system (INC-015): `system` (`id`, `name`) and `objects`, each with `id`, `kind`, `name` (`null` if unknown), `km` (star-centred grid position, live for ships and beacons), `parent` (the id of the body it orbits; `null` for the star, ships and beacons) and `radiusKm` (`null` for ships and beacons). The observing ship is not included; its own position is in `nav`. |

Each object has these fields: `index` (a short reference, stable for the session), `id`, `source` (`ch1`), `kind`, `name` (`null` if unknown), `rangeKm`, `bearing` and `pitch` (degrees, measured against the system grid).

A scan contact carries presence and geometry only: `index`, `id` (an opaque `contact:<n>` reference, kept by the observing ship so that all its consoles and channels use the same one, and that never encodes which ship it is), `source` (`scan:passive`), `rangeKm`, `bearing` and `pitch`. It has no name, kind or hull. A scan contact is not yet linked to the same object's Channel 1 entry, so the derelict appears both as a beacon in `LIST` and as a contact in `SCAN`.

A target is an `index` from `LIST` or `SCAN`, an `id` the session has been shown or the ship knows (on Channel 1, or a contact it holds, such as `contact:1` from the grid channel), or a Channel 1 name.

**Orders** pass the XO, then the alert gate. At green alert an order replies `status: "pending"` with `confirm` (the three confirming commands) and `expiresInS` (60 seconds of simulated time); a new order replaces a pending one. At yellow or red it replies `status: "engaged"` at once. Both carry `order` (its `type`, `target` as the player named it, range or radius as given and `centreKm`, the `speedMs` it will fly at, and `override`) and `notes`, such as `speed_capped_at_top_speed` or `orbit_speed_limited_by_acceleration`. `COURSE` reports `cas.engaged` when collision avoidance changed the course on the last tick, and counts each time it engaged; it never says why. Planned stops brake on the positional thrusters with the nose kept forward. Only in an emergency (collision avoidance with no room left, or `EMERGENCY STOP`) does the ship flip and burn its main drive (`flipAndBurn`), and then the alert goes to yellow if it was green, and back to green when the flip ends, unless the pilot set the alert meanwhile (INC-022). Every other order brakes on the thrusters.

**Ranges** (INC-010). Every range a player gives (`ORBIT ATDISTANCE`, `APPROACH WITHIN`, `KEEP RANGE`, `GOTO R`, `WARPTO AT`) is measured beyond the target's safe radius: its radius plus the ship's collision radius plus the 0.2 km collision-avoidance margin. The order flies to that sum, reported as `centreKm` (the distance between centres), while `rangeKm` or `radiusKm` echo the range as given. When a range is given, `notes` has `safe_radius_added` and `messages` says "Adding safe radius of destination object to the distance to correct destination." Without one, orders stop 1 km beyond the safe radius. A distance takes a unit attached to the number: `8m`, `1.5km`, `2au`; a bare number is km. It may be 0 (right at the safe radius, INC-011), or `MIN`, which is the same; a negative or malformed distance is `invalid_arguments`.

**MIN and MAX** (INC-012). `MAX` as a speed (`ORBIT … SPEED MAX`, `ORBIT … ATSPEED MAX`, `SPEED MAX [OVERRIDE]`) is resolved when the order is given: the hull's top speed (three times it with `OVERRIDE`), and for an orbit no faster than the drive can hold at its radius, which is kept. The reply's `order.speedMs` is the speed chosen, `notes` has `speed_max`, and `messages` says "Using the maximum speed for this order." `MIN` as a speed and `MAX` as a distance are reserved for limits that do not exist yet (a minimum orbit speed under gravity, lock and weapon ranges) and give `no_limit`. Arrival and range are judged to 1 m.

**Drop-out margin** (INC-017). Every `WARPTO` drops out short of where it was aimed (the range above, or a bookmark or point) by 10 times the ship's diameter (twice its collision radius: 1 km for the tutorial hull), toward the ship, and is then scattered uniformly within one diameter. The order's `km` is the actual drop-out point; `notes` has `dropout_margin` and `messages` says "Dropping out 10 ship diameters short of the destination, scattered by up to one diameter, to stay clear of its safe space."

**WARPTO** (product.md, Piloting, H-Space transit). The ship turns to the arrival point and gains speed along the line while its EX spins up (10 s for the tutorial hull). Once the spin-up is done and the nose is within 5° of the line, it uses one of its cool-EX charges (3, each unusable for 180 s after a jump) and enters H-Space. There, space is compressed 1.25 × 10⁷ times, and the ship accelerates from its entry speed to its top speed and slows to 0 at the end, so entering at speed shortens the transit. A ship in H-Space is outside C-Space: no scan sees it and collision avoidance ignores it. Every navigation order is refused with `in_transit` until it drops out, at rest, at the arrival point (phase `arrived`), where it then keeps station. A warp under 150 km is refused with `warp_too_short`. With no charge ready it is refused with `no_ex_charge`, whose error carries `readyInS`.

The simulation runs while a player is connected to the system, and freezes when the last connection closes.

An error looks like `{"cmd": "...", "ok": false, "error": {"code": "...", "message": "..."}}`. The codes are `invalid_arguments`, `name_taken`, `logon_failed`, `ship_not_available`, `not_logged_on`, `channel_restricted`, `unknown_channel`, `unknown_command`, and for orders `warp_too_short`, `no_ex_charge`, `in_transit`, `unknown_target`, `not_permitted`, `order_refused` (the XO gives its reason), `invalid_destination` (no reason is given), `no_limit` (MIN speed or MAX distance, which have no value yet), `no_pending_order`, `no_active_order`, `ship_not_active` and `invalid_target` (a bookmark or point where only an object will do). For bookmarks they are `invalid_name`, `bookmark_exists`, `bookmark_limit` and `unknown_bookmark`.
