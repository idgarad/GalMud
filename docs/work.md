# Work authority

## Candidates: navigation parity with EVE Online (not authorized)

The lead's goal (2026-12-09) is parity with EVE Online in what a pilot can do with a ship's movement, using this setting's physics (product.md, Piloting). These are candidates in a likely order. Each is authorized separately.
1. **INC-008 WARPTO** (H-Space transit to an object). Authorized, below.
2. **Bookmarks and other warp targets:** BOOKMARK a location; WARPTO a bookmark, grid coordinates or bearing/pitch/range; ALIGN TO (prepare a warp without jumping).
3. **Docking:** DOCK and UNDOCK at the station (docking range, the docked state).
4. **Star gates:** JUMP through a linked gate (J-Space, gate-assisted: no entry speed needed). Using one is the tutorial's graduation.
5. **Routes and autopilot:** a destination several warps or jumps away, flown automatically. This needs more than one system.
6. **Later, with other systems:** warping a fleet (delegation), interdiction (the lore has no numbers yet), cloaking, propulsion modules, EX drag, and H-Space terrain (compression that varies along the route).

## Candidates: views (not authorized)

- **Context actions on objects** (project lead, 2026-12-09; product.md, Views). Right-click actions on objects in a view's lists, filtered by the view's permitted functions and the object's kind: for example, LOCK and EWAR in one tactical view, primary weapons in another. Prerequisites: views defined in Lua with their permitted functions (the views-and-grants work), and LOCK, EWAR and weapons commands. Until grants exist, a layout could declare its menus, but the menus would not be a security boundary.
  - **First slice, for testing** (lead, 2026-12-09): right-clicking an object in a list (e.g. the derelict) offers ORBIT, APPROACH, KEEP RANGE, GOTO, WARPTO and so on, with nested choices such as WARPTO → 0m. The menus are defined in the client's Lua layout and send ordinary commands.
  - **Notes for that slice:** a menu command should use the object's stable `id` (e.g. `beacon:1`), not its LIST index, because indexes change as the ship moves. `0m` is refused today, since distances must be positive. Allowing zero would mean stopping right at the safe radius (EVE's "warp to 0"); that needs the lead's decision.
- **Stellar Cartography, territory scale** (lead, 2026-12-10; from INC-015). Regions, sectors, systems and gate links, as in GalaxyGen11's atlas. It needs territory data (the ADR 001 import) or several systems to show.
- **The crew's summary of events while logged off** (lead, 2026-12-10). When a player returns, the crew tells them what happened while they were away. It builds on the saved order history (INC-022) and needs events recorded while the player is offline. It would likely be an Operations view item (lead, 2026-12-10: "That 'While you were gone' summary would likely be a Operations view item"). Following the views-as-API direction, the summary would go on a channel, and the layout would present it in Operations.
  - **The shape the lead agreed (2026-12-10):** a general log panel showing events from when the player left until now.
  - **Pieces:**
    - The server records when the player left: the last of the account's connections closing, not the last logon. LOGON reports it, for example as `lastSeenUtc`.
    - A saved event log on the server. INC-022's order history is a first piece.
    - A way to fetch past events, for example `LOG SINCE <time>` with channels and a filter, plus channels for live events.
    - A general log panel kind in the layout API, which the default layout puts in Operations.
  - **Several channels into one panel** (lead): the panel names its source channels and a filter, and merges their events in time order. For example, HITs and MISSes from the missile and gun channels, drones left out. Events on every channel need a common envelope: channel, time, type, then their own fields.
  - **Caveat:** a home system is frozen while its player is away, so until territory events or crew exist, the log will mostly be empty.
- **GET POSITION <target> BY <frame>** (lead, 2026-12-10). The first ship method in the item model, for the tutorial ship. It returns a target's position relative to SELF, a star (system coordinates) or CORE (the galactic core). The agent's notes for when it is shaped:
  - **It generalises what exists.** WHERE already reports the ship's fix in frame `star`. The grid feed already gives `relKm`, bearing and pitch: positions BY SELF.
  - **A feed is a method directed into a channel.** The nav feed is already, in effect, COURSE called five times a second and pushed. A general rule would let a view direct any method's result into a channel at a rate.
  - **The answer is only what the ship knows.** A target's position comes from Channel 1, sensors or a fleet channel, with its source and fidelity. It is never the server's truth about an object the ship can't see.
  - **CORE needs galactic coordinates,** which systems don't have yet (the `systems` table has only an id, campaign and name). GalaxyGen11 has them, so this waits for the territory import (ADR 001).
  - **Precision across the galaxy:** a single double in km resolves only to about 100 km at galactic distances. Positions should be kept as a system plus local km, and combined only when converting, never as one large number.
- **Device channels and their specifications** (lead, 2026-12-10; for when ships are fitted). Each module or device on a ship opens its own channel automatically when it is fitted. Its entries follow the specification for its kind of device, for example a turret's angle of fire, temperature and heat generation. What it needs:
  - A published specification for each kind of device: fields, units and a version, for example as JSON Schema, so that players' own layouts can rely on them.
  - A way to find what's available: the ship's channels, the device each comes from, and its specification and version, for example a CHANNELS command.
  - The common event envelope (channel, time, type) on every device channel, so panels can merge channels.
  - **Items as classes** (lead, 2026-12-10; product.md).
    - **The definition is the class:** each property with its units, static or variable, a baseline for variable ones, and display helpers.
    - **The channel carries instances:** the current values. An entry can be inspected to find its definition.
    - **Methods are called through the API.**
    - **Grants:** a method call is still a command to the ship, so the server checks it against the caller's grants, as with every order. A view without the function can see a device but not call it.
  - **Stock aliases** (lead, 2026-12-10). Ships have mounting points and slots, and a device's channel can be named by either of two stock aliases:
    - **The mount:** `MOUNT_01`.
    - **The mount and the device:** `m01_50mmHRG`, for a 50 mm Heavy Rail Gun in Mount 01.
  - **The two aliases bind differently, which is useful.**
    - `MOUNT_01` means whatever is in that mount. A layout bound to it survives a refit, even to a different kind of device, and the mismatch is handled quietly (lead, 2026-12-10: "we ask and ignore as appropriate"). A panel asks for the fields it wants; a field the device does not have reads as not available (NA), never as an error. For example, the rate of fire of a Radar Booster in MOUNT_01 is NA. So the specifications must let a reader skip what it doesn't know and miss what isn't there, as with XML.
    - `m01_50mmHRG` means that particular gun in that mount. After a refit it simply goes quiet or disappears.
- **Shared sensor channels on the chart** (lead, 2026-12-10). "A fleet or wing might create a channel to share sensor data to track down event sites, anomalies, etc." The chart shows whatever feeds its view declares, so each new channel adds to it.
- **A forensic archive for replay** (lead, 2026-12-10). PostgreSQL, not the MUD, should handle moving the archive out ("at worse we can do dump to archive files and trim easier"). And the archive's purpose: "If someone wants AI to render and reanimate a battle for example, we can extract the logs and give it to an AI to reconstruct the battle in an offline rendering pipeline so we want to have accurate logging of objects, positions, timing, etc. Forensic level information to reconstruct\replay an event." The agent's notes (JUDGMENT, not yet decided):
  - **INC-023's sampling is not enough.** It keeps positions once a second and the grid every 5 s, so a battle could not be reconstructed from it. The truth must be logged at the simulation's own rate (20 ticks a second), with the tick number as well as UTC.
  - **Truth, events and perception.** The archive needs every object's state per tick (position, velocity, facing, thrust, phase); every event (orders, alerts, warps, collision avoidance, later shots, hits and destruction) on the tick it happened; and what each ship perceived (its channels), so a replay can also show what each captain knew.
  - **Static context.** Bodies, hulls and their sizes, and the version of each entry type's definition, so a renderer knows what it is drawing.
  - **Gaps are recorded.** A system's freeze and thaw are events, so a renderer knows time stopped rather than data being lost.
  - **Volume.** About 80 bytes per ship per tick as numbers, 20 times a second, is roughly 140 MB per ship per day uncompressed, much more as JSON. So the truth belongs in plain numeric columns, written with COPY, in daily partitions that are dumped compressed and dropped.
  - **Sampling by what a thing is** (lead, 2026-12-10: "Would it make sense to put missles and weapons on their own channel with better sampling rate? A lot of static information doesn't need to be logged like planet locations."). The agent's proposal (JUDGMENT): static things such as bodies and hull definitions logged once per archive period and on change; ships logged when their true state drifts more than an error bound (for example 1 m) from what the last logged state predicts, plus a keyframe every second; missiles and drones on their own channels at every tick for their short lives; ballistic shots as events only (fired, with origin and velocity; hit or expired, with the point); events always. The simulation's tick is the ceiling: finer missile tracks would need the simulation to sub-step them.
  - **Retention, rollback and replay** (lead, 2026-12-10: "I think 3 days is fine for retention. We may want to roll back the system due to glitches, exploits, etc. We then may want to do a replay to bring it forward. We might not replay ship activity but we might replay the economy or manufacturing events."). Decided: 3 days in the database. The agent's notes (JUDGMENT):
    - **Two records with different jobs.** The forensic archive is sampled state, for looking at. A replay journal is every input that changes the economy or manufacturing, in order, never sampled, for re-applying.
    - **Rollback is PostgreSQL's point-in-time recovery** (a base backup plus the write-ahead log), restoring the game database to a moment, kept for at least the 3 days.
    - **The journal and archive must live outside the database being rolled back** (a separate database, or exported first). Otherwise a restore erases the very events it is meant to replay.
    - **Replay needs:** one global order of events; handlers that give the same result each time and can't apply an event twice; a filter to leave out the exploit or glitch (by player, event or time); and a rule for an event that depended on something not replayed (for example cargo a ship moved), such as holding it for a game master to decide.
  - **Re-simulation is a bonus, not the record.** The simulation's randomness is seeded and kept in orders, so replaying orders could reproduce a fight. But it would break whenever the simulation's code changes, so the recorded truth is what counts.
- **INC-024 (next, chosen by the lead 2026-12-10; first numbered INC-023): the 3D local grid.** Navigation's local grid defaults to 3D (drag to rotate, wheel to zoom, a 2D toggle), with the current leg drawn: a line from the ship to its destination or target, the target highlighted. That needs the order's target as a channel id, without revealing an unidentified contact's ship id.
- **The chart control in Navigation** (lead, 2026-12-10: Stellar Cartography "will also begin building out capabilities for the Navigation screens"). For example, a 3D local plot.

## INC-023 · Channels: owned, typed, time-limited entries with an archive

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit f368097. Authorized by the project lead on 2026-12-10: "I want to make sure you understand our general philosophy on how we are sharing information via channels. YOu may need to take a moment to refactor based on that understanding", with "don't forget an owner and messages should have a time to live... we will log channel information to archives so we can potentially recreate events... a stock set of server-side only channels that hold information like ship positions". Asked whether to refactor now, the lead answered "Yes, including the archive", which also decides ADR 006. During the work: "We can allow the client to cache any channel history they have recieved as they see fit."

**Acceptance criteria**
1. **Channels, not feeds.** `nav`, `grid` and `ch1` are channels: each has an owner (`ship:<id>`), a source method run at its rate, entries kept in memory for a time to live, and stock aliases (`1` and `channel1` for `ch1`). Every subscriber of a channel gets the same entries; nothing in an entry depends on the connection (so no LIST indexes).
2. **A common envelope** on every entry: `channel`, `owner`, `seq`, `utc`, `ttlS`, `type`, `source`, `data`.
3. **A server-only stock channel.** `positions` (Channel 0) holds every ship's true position and velocity for each running system, and cannot be subscribed (`channel_restricted`).
4. **An archive separate from memory.** Entries are sampled into a `channel_archive` table at a per-channel interval; TTL never touches the archive.
5. **Discovery.** `CHANNELS` lists what the connection may subscribe to, with owner, type, rate and TTL.
6. **A log panel kind.** `window{ kind = "log", sources = {...}, filter, format, max }` merges entries from several channels in time order. The default layout has a Ship's log in Operations as an example. `on_channel` replaces `on_feed`, and `view{ channels }` replaces `feeds`.
7. The protocol, the client API, ADR 006 and the MAN pages describe it, and the full regression with the live tour passes.

**Excluded.** Device channels, view grants on channels, archive retention and reads (`LOG SINCE`), a "while you were gone" summary, the 3D local grid (INC-024).

**Result (2026-12-10)**
- **Server** (`Server/GalMud.Server/Channels/`):
  - `ChannelModel.cs`: `ChannelEntry` and its envelope, `ChannelSpec` (name, aliases, owner kind, type, rate, TTL, archive interval, server-only) and `StockChannels`.
  - `ChannelHub.cs`: one `ChannelInstance` per channel and owner (entries within their TTL, a sequence, subscribers), publishing, the archive queue, and each ship's contact references, which moved here from the session so every console and channel of a ship uses the same `contact:N`.
  - `ChannelSources.cs`: the methods behind `nav` (COURSE plus time and position), `grid`, `ch1` and `positions`, moved out of `GameSession`.
  - `ChannelServices.cs`: `ChannelPump` (every 50 ms, runs each subscribed channel that is due, and `positions` for every running system) and `ChannelArchive` (a batch insert every second and at stop; errors are logged).
  - Schema 8 adds `channel_archive`. `GameSession` subscribes to hub instances, drains them in time order, adds `CHANNELS`, and accepts as a target an id its ship knows (on Channel 1, or a contact it holds). `unknown_feed` is now `unknown_channel`.
- **Client:** `on_channel`, `view{ channels }`, `LayoutHost.DispatchChannel` and `Channels`, and the `log` window kind (sources, optional filter, format, max; errors reported as `log '<id>': ...`). The desktop client and CLI show log windows as lists. The default layout reads `entry.data`, drops LIST indexes from channel-built lines and plot labels (names or ids instead), and adds the Ship's log.
- **Docs:** ADR 006 decided, with the archive approach as JUDGMENT; ADR 005 notes the feeds are superseded; Server and Client READMEs; MAN subscribe and channels. `tests/live/warp-tour.ps1` reads the `ch1` entry's `data`.
- **Known gap:** grid, Channel 1 and system list lines no longer show LIST indexes. Pilots use names, ids, menus or the LIST window.
- **Tests:**
  - T102 (hub): one instance per owner; two readers get the same entry objects; entries leave memory at their TTL while `seq` goes on; the archive samples every 5 s for `grid`; the envelope's fields in order.
  - T103 (server): CHANNELS lists `nav`, `grid`, `ch1` with the ship as owner and `ch1`'s aliases; `SUBSCRIBE 0` is restricted; nav entries carry the envelope with rising `seq`; after a flush the archive holds the ship's `nav` and the system's `positions` with this ship in it.
  - T104 (client): a log merging two channels in time order, a late entry placed first, a filter, a source left out, `format` returning nil, `max`, and the declaration errors.
  - T105 (client): the default Ship's log keeps a line only when the alert or phase changes, and styles red alert.
  - Existing tests moved to channels and the envelope: server T50 to T53, T58, T88, T93, T96, T98; client T54 to T56, T67, T74, T91, T99.
- **Mutation checks** (files restored): no TTL pruning made T102 fail; archiving every entry made T102 fail; appending log lines unsorted made T104 fail.
- **Final run:** `.\regression.ps1 -Live` gave **PASS** in 630 s: server 140 of 140, client 38 of 38, every command PASS, and the live warp tour passed (`Reports/regression/20261210T124219/report.md`). The Test server it started was stopped. Afterwards only wording changed (product.md, MAN course, the names of T50 and T51); T50, T51, T68, T95 and T96 were run again and passed (5 of 5).

**Test cases**

| ID | Case | Expected |
|---|---|---|
| T102 | 20 grid entries a second apart on one instance; two readers; reading at t=19 and t=40; the archive queue | Same entry objects for both readers; seq 11 to 20 held at t=19, none at t=40; archived at t=0, 5, 10, 15 |
| T103 | CHANNELS, SUBSCRIBE 0, SUBSCRIBE NAV, then an archive flush | nav, grid, ch1 owned by the ship; channel_restricted; envelope with rising seq; archive rows for nav and positions |
| T104 | A log over missiles and guns with a filter, max 3; bad declarations; a failing format | Lines merged by time, filtered and capped; errors name the problem; the format error is reported per log |
| T105 | Five nav entries, two repeating the previous state | Three log lines, the red one styled alert |

**Stop condition.** The tests and the full regression with `-Live` pass, and the records are updated.

## INC-022 · Automated alerts end with their operation; order history outlasts a freeze

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit f368097. Authorized by the project lead on 2026-12-10, deciding an open piloting question: "Yellow alert can stop once the flip and burn is completed. In general an automated alert status ends when that operation or circumstance ends." Then, while this was in progress: "command history should persist a freeze and that history should live server side anyway, that way someone reconnecting can see where they left off."

**Acceptance criteria**
1. When the ship raises its own alert for an operation (today only a flip and burn, green to yellow), the alert returns to its earlier level when the operation ends.
2. If the pilot sets the alert while that operation runs, their setting stands when it ends.
3. An alert that was already at or above the automated level is not the ship's to lower.
4. The order history (INC-021) is saved with the ship and comes back when the system thaws. "How long ago" counts the real time, the frozen time included, and the active order is still marked.

**Result (2026-12-10)**
- **Alerts:** `ShipState.AlertBeforeAuto` remembers the level the ship raised the alert from. `NavEngine.RaiseAlert` sets it, and `EndAutoAlert`, called by `EndFlip`, restores it. The pilot's ALERT (`OrderPipeline.SetAlert`) clears it, so the pilot's choice stands. Like `FlipAndBurn`, it is not saved: a ship frozen mid-flip stays at yellow after thawing. MAN alert, MAN emergency-stop, the Server README and product.md say so.
- **History:** schema 7 adds `ships.order_history` (jsonb). `OrderRecord.ToJson` and `FromJson` turn simulated times into real UTC times and back, since simulated time restarts at load. After loading, the newest entry shares the ship's order object when the two match, so it is still marked active.
- **Tests:**
  - T101 (engine): an emergency stop at green goes to yellow and back to green at rest. At yellow or red the alert stays.
  - T101 (server, live simulation): the same flip with no ALERT ends at green. With ALERT RED, YELLOW or GREEN sent during the flip, that alert stands.
  - T102: the JSON round trip with real times (an hour frozen is counted). The server freezes the system after HOLD, and on reconnecting COURSE lists hold (active) and orbit, with the frozen second counted.
- **Mutation checks** (files restored): not calling `EndAutoAlert` made 2 T101 tests fail; not clearing the marker on ALERT made the RED and YELLOW cases fail; not loading the history made T102's freeze test fail.
- **Final run:** `.\regression.ps1` gave **PASS**: server 138 of 138, client 36 of 36 (`Reports/regression/20261210T115655/report.md`). The first INC-022 engine run failed because the test allowed only 60 s for a flip that takes about 78 s; the test was fixed, not the engine.

**Test cases**

| ID | Case | Expected |
|---|---|---|
| T101 | Emergency stop at green, yellow or red; on the server, ALERT sent or not during the flip | Green returns to green when the flip ends; yellow and red stay; a pilot's ALERT stands |
| T102 | History saved and read back an hour later; a freeze and reconnect on the server | Same orders, with times shifted by the frozen hour; COURSE after the reconnect shows them, the active one marked |

**Stop condition.** The tests and the full suite pass and the records are updated.

## INC-021 · Views show the task at hand; lists stop flickering

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-10, from "it is very difficult to understand what we are in the middle of doing... Polling on the Grid Object panel flickers with updates so you have to try and sneak in a right click. We need to take some time on our views to get those cleaned up and usable." The lead chose two increments (this one, then the 3D local grid), the current leg for routes, and the approach: "defining a Banner Panel and filtering the information channel to display just the current order... treat this like an API" (product.md, Views).

**Acceptance criteria**
1. **The information is on a channel.** The nav feed and COURSE carry `orders`: the last 10 orders that took effect, newest first, each with the command that gave it, the order, how long ago, and whether it is active.
2. **A banner panel kind.** `window{ kind = "banner" }` is a strip of lines across the top of its view, above the buttons. It is filled by `set_items`, or by `set_text` with one line per text line, and its lines get object menus like a list's.
3. **Line styles.** List and banner lines take `style = "bold" | "dim" | "alert"`; anything else stops the layout with a message naming the allowed values.
4. **Lists don't flicker.** A push updates rows in place, adding or removing them only at the end, so the row under the pointer stays put and a right-click lands.
5. **The default layout uses them.** A task banner on Command, Navigation, Stellar Cartography and Operations shows the current order in plain words with its phase and speed (bold), any order awaiting ENGAGE and collision avoidance (alert), and the two orders before (dim). Operations subscribes to the nav feed and lists the orders, the active one in bold.

**Excluded.** The 3D local grid and the current leg on the plot (INC-023, next; first numbered INC-022). Multi-leg routes. Showing the target's range in the banner: the order names its target only as the pilot typed it, and giving it a channel id must not reveal an unidentified contact's ship id. That is for INC-023.

**Result (2026-12-10)**
- **Server:** `ShipState.History` holds up to 10 `OrderRecord`s, written by `NavEngine.Engage`, the only place a ship's order changes. `CourseFields` publishes them as `orders`, so they appear in both COURSE and the nav feed. As built, the history was in memory only, so a system that froze and thawed started empty. INC-022 saves it with the ship, at the lead's direction. The verb is the command that gave the order, so an order confirmed by ENGAGE is recorded as, for example, `orbit`. The Server README and MAN course document the field.
- **Client API:**
  - `WindowKind.Banner`, and `ListItem.Style`, which LayoutHost validates.
  - `RowModel` and `LiveRows.Update` in Client.Core: each row keeps its object while its line changes.
  - The desktop client draws banners as a strip above the view's buttons and renders styles: bold; dim at 55 % opacity; alert in bold orange-red.
  - The CLI marks styles with `* `, `! ` and `- `.
- **Default layout:** `task_<view>` banners on four views, an `orders` list in Operations, and `task_phrase`, which turns an order into words ("Orbit Home I at 50.0 km", "Warp to Gate A", "Hold position").
- **Tests:**
  - T98 (engine and server): history kept to 10; the order and time recorded; COURSE and NAV list them newest first, with the active one marked and a pending order left out.
  - T99 (client): banner kind, styles and their validation, and the default layout's banners and order log from one nav push.
  - T100 (client): rows are kept in place, and only the tail changes.
- **Mutation checks** (files restored): clearing and refilling the rows made T100 fail; not recording history made both T98 tests fail.
- **Final run:** `.\regression.ps1` gave **PASS**: server 129 of 129, client 36 of 36 (`Reports/regression/20261210T112416/report.md`).
- **On the Test server** (CLI, as TestUser1): `ALERT RED`, `ORBIT 'Home I' AT 50km` put "* NOW: Orbit Home I at 50.0 km | approaching | 2 m/s" on all four task banners and "(active)" in the Operations order log. A second session, `WARPTO 'Gate A'` then `HOLD`, showed "NOW: Hold position" with "- before: Warp to Gate A (3 s ago)". The first session's orbit was gone, because the system froze between sessions (in-memory history, as above). The Test server and database were stopped afterwards.
- **Not tried by hand:** the desktop client's banner and right-clicking during pushes. The rows are kept in place (T100), but whether the right-click now lands reliably needs the lead's eye.

**Test cases**

| ID | Case | Expected |
|---|---|---|
| T98 | Engine: orders engaged; server: ORBIT pending, ENGAGE, SPEED 50, HOLD, then COURSE and a NAV push | Up to 10 kept, oldest dropped; `orders` newest first (hold, speed, orbit), the active one marked, nothing for a pending order |
| T99 | A banner and styled lines; a bad style; the default layout given one nav push | Banner lines and styles as set; a message naming the allowed styles; task banners on 4 views and the Operations log as specified |
| T100 | Rows updated with the same count, fewer, then more | Same row objects; no collection change for the same count; changes only at the tail |

**Stop condition.** The tests and the full suite pass, the default layout shows the task on the Test server, and the records are updated.

## INC-020 · A regression script with a report

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-10: "we should have a powershell script to run a regression test and produce a report."

**Acceptance criteria**
1. `regression.ps1` at the repository root runs the server and client suites and writes a Markdown report under `Reports/regression/<timestamp>/`, with the raw results beside it.
2. The report gives the commit tested (and whether the tree had uncommitted changes), each suite's totals and result, every failed test with its message, and per command the tests that cover it (from the `[Covers]` marks) and whether they passed.
3. `-Live` also runs every script in `tests/live/` against a Test server. It reuses a running one and leaves it running. Otherwise it starts one and stops it afterwards, with its database if it started that too.
4. Results use the contract words: PASS, FAIL, BLOCKED (for example, Docker not running), NOT RUN. The exit code is 0 only if everything run passed.

**Result (2026-12-10)**
- `regression.ps1` (Windows PowerShell 5.1 compatible). Its options are `-Live`, `-Configuration` (Release by default) and `-Filter`. The Server README's Test section says how to use it.
- **Filtered run:** `.\regression.ps1 -Filter "FullyQualifiedName~Inc019|FullyQualifiedName~T89"` gave PASS, server 2 of 2 and client 1 of 1. The report listed all 26 commands, each NOT RUN under the filter.
- **Failure path:** with a T97 assertion broken on purpose, the run gave FAIL with exit 1, and the report showed the test's name and its assertion message. The client suite, which matched no tests, showed NOT RUN. This run found a crash on an empty TRX, which is now fixed. The test was restored.
- **Full run with -Live:** `.\regression.ps1 -Live` gave **PASS** in 621 s (`Reports/regression/20261210T095550/report.md`). Server 127 of 127 and client 33 of 33 passed, all 26 commands PASS, and the live warp tour passed 7 of 7 legs with no collision-avoidance warning in flight. The script started the Test server and database and stopped both afterwards.
  - **Defect found and fixed:** the first `-Live` run hung after starting the Test server. The launcher ran as a child PowerShell with its output piped, and the background server inherited the pipe, so it never closed. The launcher now runs in the script's own process, with its output going to a log file. The hung run was stopped, and the Test server it had started was stopped too.

**Stop condition.** A full run with `-Live` gives a PASS report, the README says how to use it, and the records are updated.

## INC-019 · Aligning for a jump stays clear of the body ahead

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-10, answering INC-018's observation that aligning toward a target behind the nearby body engaged collision avoidance: "Remember we can jump from a standstill we just have to add transit time to the jump to account for the accelration while in H-Space."

**Acceptance criteria**
1. While a warp aligns, or ALIGN TO lines up, the speed the nav computer asks for toward any body is limited so the ship can always stop at that body's safe radius plus the drop-out margin (10 ship diameters). Speed along or away from the body is not limited.
2. With a body close ahead, the ship turns and spins up without closing, enters H-Space at about 0 km/s, and the transit takes the kinematic time from rest (`TransitTimeS(distance, 0, hull)`). Collision avoidance never acts.
3. On a clear line, the ship still builds speed while aligning, as before.

**Result (2026-12-10)**
- `NavEngine.ClearAlongLine`, used by `Desired` for an aligning WARPTO and for ALIGN TO. For each body the ship is closing on, it removes the part of the closing speed above `ArrivalSpeed(gap)`, where the gap runs to the safe radius plus the drop-out margin. Removing only that part, not scaling the whole velocity, matters: the drop-out scatter can tilt a clear line slightly toward a body the ship is parked beside, and scaling then stopped the ship entirely (found by T97's clear-line case).
- **T97** (`Inc019EngineTests`, 2 tests): parked at the margin with the target straight through the planet, the warp enters H-Space at 0 m/s, never comes inside the margin, takes `TransitTimeS` from rest, and has no collision-avoidance warnings. Parked 5 km out, it never comes inside the margin either. Toward a target off to the side it still enters at speed. ALIGN TO the far target turns the ship without moving it.
- **Mutation check:** with the limit removed, both T97 tests failed. The file was restored.
- **Docs:** MAN warpto (the aligning phase) and MAN align say the ship never gains speed toward an object it could not stop short of, and may jump from a standstill.
- **Final run:** `dotnet test Server/GalMud.Server.Tests -c Release` and `dotnet test Client/GalMud.Client.Tests -c Release`: **server 127 of 127 and client 33 of 33 passed.**
- **Live tour:** on the Test server, as TestUser1 (`Reports/live/warp-tour-20261210T075744.log`): **7 of 7 legs passed, with no collision-avoidance warning in flight on any leg.** The first leg, planet to station (behind the planet), is the one that engaged collision avoidance in INC-018. Every drop-out was at rest, 0.000 m from the reply's drop-out point, and 9.27 to 10.31 diameters clear. The Test server and its database were stopped afterwards.

**Test cases**

| ID | Case | Expected |
|---|---|---|
| T97 | Engine: WARPTO and ALIGN TO toward a target behind the planet the ship is parked beside; and toward one to the side | Behind: no closing, H-Space entry at 0, transit time from rest, no CAS. Side: entry at speed |
| Live | `tests/live/warp-tour.ps1` on the Test server | Every leg passes; the first leg (planet > station, behind the planet) has no collision-avoidance warning |

**Stop condition.** T97 and the full suite pass, the live tour passes on the Test server, and the records are updated.

## INC-018 · A regression suite for every command

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-10: "every command should have unit tests we can run in the homeworld environment", then "Yes, set that up as the next increment" for the agent's proposal: a guard that fails when a command has no test, a test for every error a MAN page documents, and live checks for the Test environment kept in the repository.

**Acceptance criteria**
1. **Guard (T95).** A test fails if any command (every MAN page name and alias) has no test marked as covering it, or any error code a MAN page lists has no test marked as covering it for that page. Marks are a `[Covers("<command>", "<code>"...)]` attribute on the test, and a mark may only name commands and codes the manual has. Documented errors that no command can produce are listed in the guard with their reason, and reported to the lead.
2. **Command suite (T96).** One test per MAN page, each against a fresh home system on the real server. Each runs every command word on the page successfully, and produces every documented error it covers.
3. **Live checks.** `tests/live/` holds scripts that fly real scenarios on a running Development or Test server, refusing any server not on this machine (the test password is public). The first is the WARPTO AT 0m tour (`warp-tour.ps1`).
4. **Docs.** The server README says how to run the suite and the live checks. MAN pages match what the commands do.

**Excluded.** Errors that are not on any MAN page (`not_permitted`, `order_refused`, `ship_not_active`, `unknown_command`). Their own tests stay as they are.

**Result (2026-12-10)**
- **Guard (T95):** `CoversAttribute`, and `Inc018GuardTests`, which reads each MAN page's "Errors:" section in both page formats.
  - **Today it covers** all 26 command names and every documented error. The three exemptions are `invalid_destination` on ORBIT, APPROACH and KEEP RANGE.
  - **Those three can't happen:** `NavEngine.TargetUsable` refuses only the ship itself (which no name resolves to) or a range inside the safe radius (which the server always adds), so no command can produce them. **Decided by the lead, 2026-12-10: "Keep just in case."** They stay on the pages and in the guard's exemptions. The guard fails if an exemption goes stale.
- **Command suite (T96):** `Inc018CommandTests`, with 12 tests covering all 21 pages.
  - Shortcuts, disclosed: `no_ex_charge` sets the charges cooling in the simulation instead of jumping three times, and `bookmark_limit` inserts 99 bookmarks in SQL, as T85 does.
  - `in_transit` is real. A warp to the star (about 100 s in H-Space) has 11 orders refused in transit, with a HOLD left pending from the align phase for ENGAGE.
- **Docs fixed by the suite:** MAN alert didn't list its `invalid_arguments` (`ALERT PURPLE`); it does now.
- **Live check:** `tests/live/warp-tour.ps1`, the WARPTO AT 0m tour. It proves a jump by seeing H-Space, or by covering the distance faster than any sub-light speed. Short transits (500 km) last less than one poll, so the first run's harness wrongly failed those two legs. It refuses servers not on this machine.
- **Mutation checks** (files restored):
  - Removing the `no_ex_charge` mark made T95 fail: "WARPTO: error no_ex_charge has no test".
  - Adding an undocumented error line to MAN where made T95 fail: "WHERE: error ship_lost has no test".
- **Final run:** `dotnet build Server/GalMud.sln -c Release --no-incremental` gave 0 warnings and 0 errors (Release, because the agent's Test server held the Debug build). `dotnet test Server/GalMud.sln -c Release --logger "trx;LogFilePrefix=inc018" --results-directory Reports`: **client 33 of 33 and server 125 of 125 passed.** Results files: `Reports/inc018_net8.0_20261210074432.trx` and `…074600.trx` (local, git-ignored).
- **Live tour on the Test server** (`Reports/live/warp-tour-20261210T073957.log`): **7 of 7 legs passed**, as TestUser1.
  - The legs were the station, moon, planet, Gate A, Gate B, the star (104 s) and back to the planet (112 s).
  - Every drop-out was at rest, 0.000 to 0.001 m from the reply's drop-out point, and 9.95 to 10.45 diameters clear of the safe radius. There were no collision-avoidance warnings while keeping station.
  - **Observed, not changed (fixed by INC-019):** the first leg left the planet for the station, which lies on the far side of the planet. Aligning, the ship accelerated toward the planet 1 km away, and collision avoidance engaged once. The jump went ahead normally. Aligning happens in normal space, so this is collision avoidance protecting the ship as designed. Whether the nav computer should align differently there is for the lead.

**Test cases**

| ID | Case | Expected |
|---|---|---|
| T95 | Guard over the MAN pages and the `[Covers]` marks | Every command and documented error covered, or listed as unreachable with a reason; marks only name documented errors |
| T96 | One test per MAN page against a fresh home system | Each command word succeeds; each marked error is produced |
| Live | `tests/live/warp-tour.ps1` on the Test server | Every leg passes |

**Stop condition.** All tests pass including the guard, the live tour passes on the Test server, and the docs and handoff are updated.

## INC-017 · Warp drop-out margin and scatter

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-10, answering INC-016's first observation: "No lore wise we should be backing off the safe space. Perhaps we should also bake in a random jitter to the destination of some factor of the ship's collision bubble (basically x10 the diameter of the ship) on top of that. So if a ship is 20 meters wide then we add an additional 200 meters to the destination. This would allow a ship doing consecutive jumps to easily do alignment without risking drifting into the safe space." The lead's design answers:
- Shape: "10x out, small scatter". Drop out 10 ship diameters short of the aim, then scatter uniformly within 1 diameter. The drop-out is always 9 to 11 diameters clear.
- Scope: "Every warp". Objects (AT or default), bookmarks and points.

**Result (2026-12-10)**
- **Engine:** `NavEngine.WarpPoint` backs the point off by `WarpBackoffDiameters` (10) × `DiameterKm` (2 × collision radius; 1 km for the tutorial hull) toward the ship. Given a seed, it then scatters the point uniformly in a ball of `WarpScatterDiameters` (1) diameter. WARPTO always passes a random seed, so the order's point, and the reply's `km`, is the actual drop-out. Every warp plan has the note `dropout_margin`, and the nav message "Dropping out 10 ship diameters short of the destination, scattered by up to one diameter, to stay clear of its safe space."
- **Collision avoidance is no longer set off by the next departure.** The INC-016 tour, which had one warning each leaving the station, the moon and the planet, now has none (T92 asserts 0 on every leg).
- **Tests:**
  - New: T94 (back-off, scatter bounds and uniformity, repeatable per seed, the note).
  - Changed: T92 and T93 (drop-outs 9–11 diameters clear; no collision-avoidance warnings), and T63, T65, T75, T84, T85 and T86 (exact drop-out points now include the margin, and server ones allow the scatter).
  - Mutation check: a margin of 0 failed all 8 tests in T92 and T94 (file restored).
- **Docs:** MAN warpto and bookmark, the server README, and product.md (the decision).
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc017" --results-directory Reports`: **client 33 of 33 and server 111 of 111 passed.** Results files: `Reports/inc017_net8.0_20261210072405.trx` and `…072514.trx` (local, git-ignored).
- **Not changed:** GOTO, APPROACH and the other sub-light orders still stop exactly at their range. The INC-016 observation that Gate A > Gate B passes through Home I in H-Space was decided by the lead as intended (product.md). No live warps were flown on the Test server; T93 runs the real command.

## INC-016 · Test: WARPTO 0m to every celestial body

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-10: "For a test case now we should do warpto 0m to all celestial objects listed to make sure they are all valid jumps." Celestial objects are the bodies LIST shows: the star, planet, moon, station and both gates. Ships and beacons are not included.

**Result (2026-12-10)**
- **Tests added** (no game code changed):
  - **T92** (engine, in simulated time, with the home template's bodies and the tutorial hull):
    - **From spawn:** `WARPTO <body> AT 0m` from the tutorial spawn, to each of the six bodies.
    - **Tour:** one ship chains station > moon > planet > Gate A > Gate B > star > planet, waiting for a cool charge when none is ready.
    - **Each jump must** be accepted, pass through H-Space, drop out at rest within 1 m of the safe radius (radius + 0.05 km + 0.2 km), and keep station there for 10 s with collision avoidance quiet.
  - **T93** (real server): on a new account's home system, `WARPTO <id> AT 0m` for each of the six bodies LIST shows. Each must reply `pending` with `safe_radius_added`, with the arrival point on the body's safe radius, on the line from the ship.
- **Outcome:** every jump is valid. All 13 warps (6 from spawn and 7 on the tour) were accepted and arrived on the safe radius at rest, and none engaged collision avoidance while keeping station.
- **Observed, not changed (for the lead):**
  1. **(Resolved by INC-017's drop-out margin.)** **Departures from 0 m can engage collision avoidance once.** If the ship leaves a body's safe radius on a line that leans into that body, collision avoidance acts once as the ship starts to move. The warp continues and arrives normally. On the tour this happened on station > moon (the line leans 0.03° into the station: a dip of about 0.2 mm), moon > planet and planet > Gate A. Departures from open space never engaged it. It is correct for a ship sitting on the boundary, but the pilot sees a collision-avoidance warning on an ordinary warp. Ignoring intrusions under the 1 m arrival tolerance would be a behaviour change for the lead to decide. T92 asserts the observed counts (0, 1, 1, 1, 0, 0, 0), so any change will show.
  2. **(Decided by the lead, 2026-12-10: this is intended; H-Space and J-Space pass through C-Space objects. See product.md.)** **Gate A > Gate B goes through the planet.** The two gates face each other across Home I, so the straight warp line passes through the planet. Only the arrival point is checked, and H-Space is outside C-Space (INC-008), so the jump is valid today. T92 asserts this geometry.
- **Mutation check:** making `AT 0m` land 100 m inside the safe radius failed all 8 INC-016 tests (file restored).
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc016" --results-directory Reports`: **client 33 of 33 and server 110 of 110 passed.** Results files: `Reports/inc016_net8.0_20261210070210.trx` and `…070319.trx` (local, git-ignored).
- **Limitations:** the flights ran in the engine, not as live warps on the Test server. A live tour would take about 10 minutes of real time because of the 180 s charge cooldowns. T93 covers the real command and the database-loaded bodies.

| ID | Case | Expected |
|---|---|---|
| T92 | Engine: WARPTO AT 0m to each body from spawn, and a tour of every body | Every jump valid; drop-out at rest on the safe radius; station kept 10 s with no collision avoidance; observed departure counts as recorded |
| T93 | Server: WARPTO `<id>` AT 0m for each body LIST shows | `pending`, `safe_radius_added`, arrival point on the safe radius on the line from the ship |

## INC-015 · Stellar Cartography view: the system chart

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-10: "we need another view, Stellar Cartography. This will be our solar system scale information. While navigation is meant for local information, the Stellar Cartography will give us Territory to Solar System scale information." The lead's design answers:
- Scope: "System now, territory later". Territory scale is a candidate (above).
- Data: "That is Channel 1 data already for celestial objects. The solar system data would be an aggregate of any relevant feeds … It will depend on what channels we feed it." So the server publishes Channel 1 as a feed, and the view's layout combines the feeds the view declares.
- Look: "We already have the general look of it established in GalaxyGen11 … we are starting to reconstruct the GalaxyGen11's Stellar Cartography capabilities into the client … The LUA should have the ability to either present the 2D or 3D view of the information." The model is GalaxyGen11's orbital chart (`app/wwwroot/chart.js`, `orbits`). It is centred on the star or on a chosen body, with log orbit radii, and drawn in plan (2D) or angled 3D that the pilot can rotate and zoom.

**Result (2026-12-10)**
- **What was built:**
  - Server: the `ch1` feed (`GameSession.Ch1PushAsync`), pushed at most once a second (`Ch1Interval`), with identities cached for 5 s and ship positions live. `Channel1Object` gains `ParentId` and `RadiusKm`. As elsewhere in the protocol, a missing value is sent as `null`.
  - Client core: `Chart.cs`. `ChartScene` is the geometry, ported from GalaxyGen11's `orbits()`: the log scale `log1p(d/min)/log1p(max/min)` and its projection. `ChartPresentation` holds the pilot's projection, focus, rotation and zoom. `WindowKind.Chart`, `set_chart`, and the view `cartography` ("Stellar Cartography", after Navigation).
  - Desktop: `ChartControl`, with orbit rings (dashed for gates), drop lines, GalaxyGen11's colours, labels on plates and a glowing centre. Drag rotates, the wheel and +/- zoom, Home resets, a click focuses, and a 3D/2D box switches projection. galmud-cli prints the scene. `launchclient.ps1 -View cartography`.
  - Layout: the Stellar Cartography view (feeds CH1 and NAV), the chart and the System objects list. The list refreshes with each CH1 push and on the first NAV fix.
  - Docs: MAN subscribe, both READMEs, and product.md's views.
- **Judgments (JUDGMENT, reversible):**
  - Orbit rings are circles on the grid plane through the foot of each body's drop line, since GalMud stores positions, not orbital elements.
  - Any body with satellites can be focused (the moon too), where GalaxyGen11 allows planets only.
  - The layout starts the chart in 3D.
- **Tests:**
  - New: T88 (two tests), T89, T90 (two tests) and T91.
  - Changed: T29, T54 and T58, for the third subscription and the new view.
  - Mutation checks (each file restored):
    - A linear scale in place of the log made T90 fail.
    - Dropping `parent` from the Channel 1 query made both T88 tests fail.
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc015" --results-directory Reports`: **client 33 of 33 and server 102 of 102 passed.** Results files: `Reports/inc015_net8.0_20261210063650.trx` and `…063758.trx` (local, git-ignored).
- **Real-host run** (Test environment, `.\launchclient.ps1 -Environment Test -As TestUser1 -Cli WHERE, BOOKMARKS -Wait 3`):
  - The chart came up in 3D, centred on Home: one body (Home I, which has satellites) and 4 markers (the beacon, the bookmarks `start` and `out`, and the ship), none off the chart.
  - The System objects list showed the hierarchy: Home > Home I (orbit 1.000 AU) > Home I-a (384400.0 km) > Home I-a Orbital (2237.0 km), plus Gate A and Gate B (100000.0 km) under Home I, and the beacon at 1.3 km.
  - The Test server and database were stopped afterwards.
- **Limitations:** the desktop chart (drawing, drag, zoom, click-to-focus, the 3D/2D box) was not tried by hand. Its geometry and pilot-state rules are tested in T90, and its data in T88 and T91. On the star's chart, everything around the planet sits on one spot, as in GalaxyGen11. Click the planet to separate it.

**Acceptance criteria**
1. **The CH1 feed.** `SUBSCRIBE CH1` pushes Channel 1 for the ship's system about once a second. A push gives the system (id, name) and every object Channel 1 carries, with id, kind, name and star-centred position in km. Bodies also give their parent's id and their radius. Ships and beacons are live; the observing ship is left out, as in LIST.
2. **A chart window.** A layout can declare `window{ kind = "chart" }` and fill it with `set_chart(id, { projection = "2d" | "3d", focus = <body id>, bodies = {...}, markers = {...} })`. Bodies carry id, kind, name, parent and position; markers (the ship, bookmarks, other ships) carry a position, label and style. Bad input gives a layout error naming the field.
3. **The chart's look follows GalaxyGen11's orbital chart.** It is centred on the focus body (the star by default) and shows that body's direct children on circular orbit rings. Distances from the centre are on a log scale between the nearest and farthest child orbit. Bodies off the grid plane get a drop line. Markers are placed on the same scale; markers beyond the chart are counted, not drawn. 2D is the plan view (+X right, +Y up, as in Navigation). In 3D the pilot drags to rotate and uses the wheel to zoom. Clicking a body with children focuses it; clicking the centre steps back to its parent. Lua's projection and focus are the starting values; the pilot's changes are presentation only and last until the layout sends a different value.
4. **The default layout** gains a Stellar Cartography view (tab after Navigation) that subscribes to CH1 and NAV. It has the chart (the ship and the account's bookmarks as markers), a system list indented by parent with each object's orbit and range from the ship, using the object menus, and the Bookmarks button. galmud-cli prints a chart window's focus, scale and plotted positions.
5. **Docs:** MAN subscribe, the server README (the CH1 feed), the client README (chart windows and `set_chart`), product.md's list of views.

**Excluded.** Territory scale; orbital motion (bodies are static); orbits other than circles in the grid plane (GalMud stores positions, not orbital elements); clicking markers; menus on the chart; the chart in other views.

**Stop condition.** All tests pass, the chart shows the home system from the Test server through galmud-cli, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T88 | 1, 4 | Server: SUBSCRIBE CH1 on a home system; the default layout against the real server | About 1 push a second; the star (no parent), planet, moon, station and gates with parents and radii; the beacon; the observer absent; UNSUBSCRIBE stops it. The layout's chart has the 6 bodies, the beacon, a bookmark and the ship; the list nests the station under the moon |
| T89 | 2 | Client: `set_chart` | Accepts the documented table; refuses a chart call on a non-chart window, a bad projection, and bodies or markers without numbers |
| T90 | 3 | Client: the chart scene | Star focus shows only its children; a planet focus shows the moon and gates; log radii between the nearest and farthest orbit; 2D is the plan view and 3D rotates; distant markers are counted off chart |
| T91 | 4 | Client: default layout | A CH1 push and a NAV push fill the chart and the system list; bookmarks become markers |

## INC-014 · Bookmarks, more warp targets and ALIGN TO

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-09 ("Lets push forward now", then choosing "Bookmarks and ALIGN": navigation parity candidate 2). The lead's design answers:
- Ownership: "Per account": private, saved in the database, tied to its system, usable from any of the player's ships. Sharing comes later.
- Creating: "Here, or a bearing/range": `BOOKMARK <name>` saves the ship's position; `BOOKMARK <name> B<deg> P<deg> R<distance>` saves a point at that bearing and range from the ship.
- ALIGN: "Align only, no spin-up": ALIGN TO turns the ship and accelerates it along the line. The spin-up still happens at WARPTO.

**Result (2026-12-09)**
- **What was built:**
  - Data: schema 6, a `bookmarks` table, with names unique per account, system and lower-cased name. `BookmarkStore` scopes every query to one account and checks the 100 limit in the insert itself.
  - Targets: `TargetKind.Point` with `TargetRef.PointKm`, for a bookmark or coordinates. A point has no safe radius, so the default standoff is the point itself and `AT`/`R` measure from it. `GotoOrder.OffPoint` keeps `safe_radius_added` off GOTO R on a bookmark.
  - Orders: `AlignOrder`, with its line fixed in `Engage`. The engine forces the nose down the line as an aligning warp does, with no spin-up. Its phase is `aligning`, then `aligned` within 5°. The order is saved as `align`.
  - Commands: BOOKMARK, BOOKMARKS, UNBOOKMARK, ALIGN TO, and WARPTO by grid and by bearing. Bookmarks resolve by index, `bookmark:N` or name, with Channel 1 checked first. ORBIT, APPROACH and KEEP RANGE refuse a point with `invalid_target`. An engaged ALIGN TO reply shows the line's bearing and pitch.
  - Client: the default layout's Bookmarks list in the Navigation view, with a Bookmarks button and its own menu (Warp to, Go to, Align to, Delete). The object menu gains Align to. The object menu now lists object kinds instead of `"*"`, so that bookmarks do not get orders that refuse them.
  - Docs: MAN `bookmark` (also BOOKMARKS, UNBOOKMARK) and `align`; MAN warpto, goto, orbit, approach, keep-range and list; the server and client READMEs.
- **Tests:**
  - New: T84 to T87.
  - Changed: T78's object menu gains Align to.
  - Mutation checks (each file restored afterwards):
    - Giving points a safe radius made T84, T85 and T86 fail.
    - Dropping the account filter from the bookmark lookups made T85 fail.
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc014" --results-directory Reports`: **client 29 of 29 and server 100 of 100 passed.** Results files: `Reports/inc014_net8.0_20261209201751.trx` and `…201856.trx` (local, git-ignored).
- **Real-host run** (Test environment, galmud-cli as TestUser1; the ship was orbiting `beacon:1` at 76 m/s beforehand):
  1. `BOOKMARK start` and `BOOKMARK out B90 P0 R2000km` were saved 2,000 km apart. BOOKMARKS listed both.
  2. `ALIGN TO out` engaged with bearing 90. After 40 s: phase `aligned`, nose on +y, 175.7 m/s, 3 of 3 EX charges, 0 collision-avoidance warnings.
  3. `WARPTO out` spun up for the full 10 s, judging by the charge's cooldown, then jumped and arrived at rest. BOOKMARKS then gave `out` at 0 m.
  4. The Bookmarks list's menu, `--pick 'bookmarks:2:Warp to > Default'`, sent `WARPTO bookmark:1` and arrived on `start` (0 m).
  5. `ALIGN TO beacon:1` engaged; `ORBIT out AT 1km` gave `invalid_target`.
  6. The agent first sent an ALIGN TO straight after a WARPTO, which replaced the warp, as any new order does while aligning. The warp was rerun on its own.
- **Observed, not changed:** `aligned` judges only the nose, as warp entry does. Coming from an orbit, about 60 m/s of sideways velocity was still left after 40 s aligned. It does no harm to the warp, since only speed along the line counts at entry, but a pilot reading "aligned" might expect it gone.
- **Limitations:** the desktop client's Bookmarks window and right-click menus were not tried by hand. Their layout is tested in T87 and through galmud-cli.

**Acceptance criteria**
1. **BOOKMARK.** `BOOKMARK <name>` saves the ship's position in its system for the account. `BOOKMARK <name> B<deg> P<deg> R<distance>` saves the point at that bearing, pitch and range from the ship. The reply gives the bookmark's id (`bookmark:N`), name and grid position.
   - A name is 1 to 32 characters: letters, digits, `-`, `_` and `.`, starting with a letter (so it is never an index or an id). Names are unique per account and system, case ignored (`bookmark_exists`). An account has at most 100 bookmarks (`bookmark_limit`) (JUDGMENT: bounds storage; can be raised).
2. **BOOKMARKS** lists the account's bookmarks in the current system, nearest first, with index, id, name, grid position, range, bearing and pitch. Indexes work in later commands, as LIST's do. Another account's bookmarks are never listed or usable. **UNBOOKMARK <bookmark>** deletes one (by index, id or name).
3. **Using a bookmark.** WARPTO, GOTO and ALIGN TO accept a bookmark by index, id or name. A name is looked up on Channel 1 first, then among bookmarks (JUDGMENT); the id always works. A bookmark has no safe radius: WARPTO and GOTO stop on it unless AT or R gives a range from it. ORBIT, APPROACH and KEEP RANGE refuse a bookmark (`invalid_target`).
4. **WARPTO grid coordinates or a bearing.** `WARPTO <x> <y> <z>` (grid km) and `WARPTO B<deg> P<deg> R<distance>` warp to that point. The usual warp rules apply: 150 km minimum, a point not inside a body, a ready EX charge.
5. **ALIGN TO <target>** (an object, a bookmark, `<x> <y> <z>` or `B<deg> P<deg> R<distance>`): the ship turns its nose to the line toward the target, fixed when the order takes effect, and accelerates along it at the order speed (SPEED applies). Phase `aligning`, then `aligned` once the nose is within 5° of the line (what WARPTO needs to enter). No EX is spun up and no charge used. A later WARPTO to the same target spins up as usual but needs no turn.
6. **Client.** The default layout has a Bookmarks list (Warp to, Go to, Align to, Delete) and adds Align to to the object menus. MAN pages, the server README and the usage text describe the new commands.

**Excluded.** Sharing bookmarks (corporation or fleet folders), bookmarks in other systems as route targets, renaming, notes on a bookmark, ALIGN TO with a spin-up.

**Stop condition.** All tests pass, a bookmark warp and an ALIGN TO behave on the Test server, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T84 | 5 | Engine: ALIGN TO a point behind the ship, then WARPTO it | Turns to `aligned` and gains speed along the line; no charge used, no transit. The WARPTO still spins up for the hull's full spin-up, then enters |
| T85 | 1–3 | Server: BOOKMARK here and by bearing; BOOKMARKS; duplicates, bad names; another account; UNBOOKMARK; WARPTO, GOTO and ALIGN TO a bookmark; ORBIT a bookmark | As in the criteria; WARPTO a bookmark drops out on it |
| T86 | 4–5 | Server: WARPTO by grid and by bearing, too-short warps, ALIGN TO forms | Arrival points as given; `warp_too_short` under 150 km; ALIGN TO engages with `aligning` |
| T87 | 6 | Client: default layout | The Bookmarks list shows BOOKMARKS; its menu sends `WARPTO bookmark:N`; the object menu's Align to sends `ALIGN TO <id>` |

## INC-013 · Clean shutdown: evict sessions when the server stops

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Requested by the project lead on 2026-12-09 (a defect seen on the Test server): "the server doesn't want to die if there is a client connected. The server should cleanly evict player sessions if it is shutting down. We should correct that now to make sure we have clean shutdowns."

**Cause.** The session loop ended only when the client left (`RequestAborted`). The server's stopping signal never reached it, so shutdown waited on every connected session until the host's timeout. In the in-memory test host, the sessions were left running instead.

**Result (2026-12-09)**
- **What was built:**
  - `WebSocketEndpoint.HandleAsync` takes the host's `ApplicationStopping`.
    - On it, a session stops its feeds and sends close 1001 with `ShutdownReason`. It drops commands that arrive after that, and ends when the client answers or `CloseGrace` (2 s) passes.
    - It does not cancel the receive, because that aborts the socket before a close can be sent.
    - The session then releases its system, as before.
  - Client: `GameConnection` answers a server's close and raises `Closed` with the reason. `ClientSession` logs it at once and raises `ConnectionClosed`, which the desktop window uses to show itself disconnected.
  - Docs: the server README (shutdown behavior; `-Stop` kills the process, so prefer Ctrl+C) and the client README.
- **Tests:**
  - T82 failed before the fix ("the pilot's connection was not closed") and passes after it.
  - The test client and fake server learned to close and answer closes.
  - Mutation check: a client that does not answer the server's close made T83 fail; the file was then restored.
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc013" --results-directory Reports`: **client 28 of 28 and server 97 of 97 passed.** Results files: `Reports/inc013_net8.0_20261209195031.trx` and `…195134.trx` (local, git-ignored).
- **Real Kestrel run** (Test database, galmud-cli as TestUser1 flying a GOTO with feeds):
  - Method: a harness in the agent's scratch folder ran the server exe on its own hidden console and sent it a console Ctrl+C, then Ctrl+Break 10 s later. The Ctrl+C was ignored, because the server had been started in its own process group. .NET treats Ctrl+Break as a shutdown request too, so the timings below are measured from the Ctrl+Break.
  - **Before the fix** (the previous commit, built in a temporary worktree, since removed): the server exited 30.3 s after the shutdown signal, the host's default timeout. The client was dropped without a close ("The remote party closed the WebSocket connection without completing the close handshake.").
  - **After the fix:** the server exited about 0.1 s after the shutdown signal. The client logged "Server closed the connection: Server shutting down." at once, and the server log shows "Application is shutting down..." followed by "System 1 frozen."
- **Limitations:**
  - `launchserver.ps1 -Stop` still kills the process (`Stop-Process -Force`). That skips the eviction and the final save of up to 1 s of state. Making `-Stop` graceful on Windows needs a stop signal the script can send to a hidden process; this is a candidate.
  - The desktop client's "not connected" display was not seen by hand; the event behind it is tested in T83.

**Acceptance criteria**
1. **Eviction.** When the server stops, each session stops taking commands and feeds. It sends a WebSocket close, 1001 "going away", with the reason "Server shutting down." A client that does not answer within 2 s is cut off.
2. **State is kept.** Each evicted session releases its system as on a normal disconnect, so the last one out freezes and saves it before the host stops.
3. **Prompt.** With players connected, including one whose client never reads, the server stops within 5 s.
4. **Client.** The reference client answers the server's close, logs "Server closed the connection: Server shutting down." when it happens (not at the next command), and shows itself disconnected.

**Excluded.** A shutdown warning broadcast or countdown to players. Reconnecting automatically.

**Stop condition.** All tests pass. A real Kestrel server stops at once with a client connected. The docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T82 | 1–3 | Server: a pilot flying a GOTO with NAV subscribed and a silent connection; stop the host | Stops within 5 s; the pilot gets 1001 "Server shutting down."; the ship can log on again on a new server |
| T83 | 4 | Client: the fake server closes with 1001 and a reason | The log shows the reason at once; the session is disconnected |

## INC-012 · MIN and MAX for distances and speeds

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-09 ("Yes, INC-012 now"):
- "for some command we likely need MIN and MAX for distances as context permits. For example Orbit AT 1km followed by a speed MAX"
- "MIN will make more sense with distances, pretty much the same as 0m for a distance since we already compute the safe distances. For Speeds that might be relevant if we are orbiting a ship and have to go as slow as possible for a special scan but can't go too slow. It will make more sense later on. For example an orbit around a planet at a given distance might require a minimum speed to hold the orbit."

**Result (2026-12-09)**
- **What was built:**
  - Server:
    - `TryDistanceKm` reads `MIN` as 0.
    - `NavEngine.MaxSpeedMs` resolves MAX for ORBIT SPEED, ATSPEED and SPEED (`NavOrder.SpeedMax`, `ChangeSpeed.Max`).
    - Plan adds `speed_max`; the nav message is "Using the maximum speed for this order."
    - The new error `no_limit` covers MIN speeds and MAX distances.
    - Speed notes now allow for rounding: a MAX speed sits exactly on its limit, and without this some radii (57 of 5,000 tried, e.g. 0.703 km) were reported as over it.
  - Default layout: Orbit > At distance > <d> > Default speed or Max speed, and Orbit > At speed > Max.
  - Docs: MAN orbit, speed, approach, keep-range, goto and warpto, and the server README.
- **Tests changed:**
  - T72 gains `MIN` (0) and refuses `MAX` and `minm`.
  - T78's At distance pick now ends in > Default speed.
- **Mutation checks** (each file restored afterwards):
  - Dropping the orbit cap from `MaxSpeedMs` made T79 and T80 fail.
  - Dropping the rounding allowance passed at first. A sweep over radii was then added to T79, which caught it.
- **Final run (Release):** the Development server was running from the Debug output, so the build and tests used `-c Release`.
  - `dotnet build Server/GalMud.sln -c Release --no-incremental` gave 0 warnings and 0 errors.
  - `dotnet test Server/GalMud.sln -c Release --logger "trx;LogFilePrefix=inc012" --results-directory Reports`: **client 27 of 27 and server 96 of 96 passed.**
  - Results files: `Reports/inc012_net8.0_20261209193432.trx` and `…193535.trx` (local, git-ignored).
- **Real-host run** (Test environment, 2026-12-09, after the Development server had been stopped):
  - `ORBIT beacon:1 AT 1km SPEED MAX` gave both nav messages and the order "at 1.0 km, 76 m/s". The ship reached `orbiting` at 76.5 m/s and held it, with 0 collision-avoidance warnings over the next minute.
  - `SPEED MIN` and `KEEP RANGE beacon:1 MAX` gave `no_limit` with their messages.
  - One collision-avoidance warning came while entering the orbit. Before this check the ship had been flying a GOTO, so it came in still moving. In the engine, the same entry from rest or at 100 m/s inbound gave none, so the warning was not reproduced.
- **Observed, not changed:** the engine check also showed that entering a 1 km orbit at the default speed while coming in at 100 m/s overshoots to about 8 km. It settles into the orbit only after about 7 minutes, because the ship brakes on its thrusters only. This is existing orbit-entry behavior (INC-005, INC-007), not caused by this increment; it is a candidate for the lead.

**Outcome.** A pilot can ask for the closest distance or the fastest speed an order allows without working out the number. The words are reserved where no limit exists yet.

**Acceptance criteria**
1. **MIN distance** is 0, right at the safe radius. It is accepted wherever a distance is: ORBIT ATDISTANCE/AT, APPROACH WITHIN, KEEP RANGE, GOTO R (and `RMIN`), and WARPTO AT.
2. **MAX speed** is resolved to a number when the order is given, and the reply's `speedMs` shows it. `notes` has `speed_max`, and `messages` says "Using the maximum speed for this order."
   - `ORBIT … SPEED MAX`: the fastest the drive can hold at that radius (the hull's orbit limit), capped at top speed. The radius is kept, not widened (JUDGMENT, recommended to and not overruled by the lead).
   - `ORBIT … ATSPEED MAX`: the same as ATSPEED at the hull's top speed.
   - `SPEED MAX` on the active order: the top speed, or the override limit with OVERRIDE. For an orbit, also limited to what the drive can hold at its radius.
3. **No limit yet.** MIN speed (in ORBIT SPEED, ATSPEED and SPEED) and MAX distance give a new error, `no_limit`, naming what is missing ("There is no minimum speed for this order yet." / "There is no maximum distance for this order yet."). Gravity, lock and weapon ranges can supply these later.
4. **Menus.** The default layout's Orbit > At distance entries become submenus: Default speed and Max speed. At speed gets Max.
5. MAN pages and the server README describe MIN, MAX and `no_limit`. Earlier tests still pass.

**Excluded.** Any real minimum speed or maximum distance (gravity, lock or weapon range). MIN and MAX on grid coordinates and bearings.

**Stop condition.** All tests pass, `ORBIT <beacon> AT 1km SPEED MAX` behaves on the Test server, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T79 | 2 | Engine: ORBIT 1 km beyond a beacon-sized body at its maximum orbit speed | Reaches `orbiting` and stays within the orbit tolerance; no collision-avoidance warnings |
| T80 | 1–3 | Server: MIN distances on each command; ORBIT AT 1km SPEED MAX; ATSPEED MAX; SPEED MAX and SPEED MAX OVERRIDE on an active GOTO; MIN speeds and MAX distances | MIN is 0 with `safe_radius_added`; MAX speeds as in the criteria with `speed_max` and no capped or limited notes; `no_limit` with the right message |
| T81 | 4 | Client: default layout picks | `Orbit > At distance > 1 km > Max speed` sends `ORBIT <id> ATDISTANCE 1km SPEED MAX` |

## INC-011 · Right-click menus on objects, zero distances, ORBIT ATSPEED

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-09:
- The candidate "Context actions on objects", first slice: "if I right-click the delerict ship I should be able to select ORBIT, APPROACH, WARPTO, etc. with nested menu options like WARPTO->0m for example. Those would be defined ultimately by the client's LUA scripts." Authorized with "sure".
- Zero distances: "Yes allow it."
- "we should have a simple way to request an orbit radius based on the ship's targeted speed also. Perhaps changing the syntax to ORBIT ATDISTANCE and ORBIT ATSPEED might work better?"

**Result (2026-12-09)**
- **What was built:**
  - Server:
    - `TryDistanceKm` accepts 0.
    - ORBIT parses `ATDISTANCE` or `AT`, and `ATSPEED`.
    - `NavEngine.OrbitAtSpeed` sizes the orbit for the speed (`OrbitOrder.RadiusFromSpeed`), with the note `orbit_radius_from_speed` and its message.
    - The general order usage text, which still said `<km>`, is now current.
  - Client core:
    - `ListItem`: lines tied to an object.
    - `MenuEntry` and `menu{}`, validated at load.
    - `LayoutHost.MenuFor` and `Pick`, and `ClientSession.ChooseAsync`.
  - Desktop: a context menu on list lines.
  - galmud-cli: `--pick`. The pick path separator is `>`, not `/`, because labels such as "100 m/s" contain `/` (T78 found this).
  - Default layout: the Channel 1, Contacts and Grid lines carry their object, and one menu for every kind offers Orbit (At distance, At speed), Approach, Keep range, Go to and Warp to.
  - Docs: MAN orbit and the range paragraph of five pages, the server and client READMEs, the layout's API notes, and the launchclient help.
- **Tests changed:** T72 now accepts `0m` and `0`, and T73's zero case became `-8m`.
- **Mutation checks** (each file restored afterwards):
  - Dropping the plain-id guard in `MenuFor` made T77 fail.
  - Sizing ATSPEED orbits with the wrong acceleration fraction made T76 fail (4 km expected, 2.22 got).
  - Refusing 0 again made T72 (two cases) and T76 fail.
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc011" --results-directory Reports`: **client 26 of 26 and server 90 of 90 passed.** Results files: `Reports/inc011_net8.0_20261209185401.trx` and `…185504.trx` (local, git-ignored).
- **Real-host run** (Test environment, galmud-cli as TestUser1, red alert):
  - `--pick 'channel1:3:Warp to > 0 m'` on the derelict sent `WARPTO beacon:1 AT 0m` and dropped out with the nav message. LIST then gave the beacon at 0.3000000 km: the safe radius.
  - `Orbit > At speed > 100 m/s` sent `ORBIT beacon:1 ATSPEED 100`: `centreKm` 4.0, `radiusKm` 3.7, with the speed message.
  - A bad pick (`Orbit > At speeds`) printed "there is: At distance, At speed" and exited with 1.
  - An earlier pick of the wrong line warped to the moon. That was the tester's mistake: the pick did what it was given.
  - The Test server and database were then stopped.
- **Limitations:**
  - The desktop context menu was built and compiles, but was not opened by hand: no one right-clicked in the running app. The menus it shows come from the same `MenuFor` that T77 and T78 test.
  - Menus are per kind of object and the same in every view. View-dependent menus wait for grants.
  - Pick paths use line numbers, which follow the list's order and change as the ship moves. Run LIST and pick in the same call.

**Outcome.** A pilot can right-click an object in a list and pick an order from nested menus, which the layout's Lua defines. Ranges can be zero (right at the safe radius), and an orbit can be asked for by speed.

**Acceptance criteria**
1. **Zero distances.** Every range (INC-010) may be 0: the order stops exactly at the safe radius. Negative distances are still `invalid_arguments`. KEEP RANGE 0m, WARPTO AT 0m and ORBIT ATDISTANCE 0m are flown without collision avoidance acting.
2. **ORBIT by distance or by speed.**
   - `ORBIT <target> ATDISTANCE <distance> [SPEED <m/s>]` is today's orbit. `AT` stays as a short form (JUDGMENT: keeps existing habits and scripts working).
   - `ORBIT <target> ATSPEED <m/s>` orbits at the radius where that speed is the hull's default orbit speed, centre radius = v²/(0.5 × acceleration), and never inside the safe radius. A speed over the hull's top speed is capped, with the usual note.
   - The reply's `notes` has `orbit_radius_from_speed`, and `messages` says "Setting orbit radius for the requested speed." It reports `radiusKm` (beyond the safe radius) and `centreKm` like any orbit.
3. **Menus in the layout's Lua.**
   - `set_items` accepts tables as well as strings: `{ text = ..., id = ..., kind = ... }` ties a line to an object.
   - `menu{ kind = "beacon" | { ... } | "*", items = { ... } }` declares a menu for kinds of objects. An item is `{ label, command }` or `{ label, items }` (nested). A command may use `{id}`, which becomes the object's id (always an id, never a LIST index, because indexes change).
   - A malformed menu stops the layout from loading. A line whose id is not a plain id (`word:number`) gets no menu.
   - Menus only build commands for the pilot to send, like macro buttons. The server checks every command as before.
4. **Clients.**
   - Desktop: right-clicking a line with an object opens its menu, and choosing an item sends the command as if typed.
   - `galmud-cli --pick "<window>:<line>:<label> > <label>"` chooses a menu item, for testing. A bad pick lists the labels that were available.
5. **Default layout.** The Channel 1, Contacts and Grid lists offer Orbit, Approach, Keep range, Go to and Warp to, each with nested ranges, Warp to → 0 m among them.
6. MAN pages, the server README and the client README describe the changes. Earlier tests still pass.

**Excluded.** View-dependent menus and grants (the candidate's later slices). Menus on the plot. Tactical commands (LOCK, EWAR), which do not exist yet.

**Stop condition.** All tests pass. On the Test server, a `--pick` of Warp to → 0 m on the derelict drops out at its safe radius. The docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T75 | 1 | Engine: KEEP RANGE 0, WARPTO AT 0, ORBIT 0 beyond a body's safe radius | `at_range`, `arrived` and `orbiting`; no collision-avoidance warnings |
| T76 | 1, 2 | Server: ORBIT ATDISTANCE, AT and ATSPEED; `0m` on KEEP RANGE, APPROACH, GOTO R and WARPTO AT; bad forms | Replies as in the criteria; ATSPEED 100 on the tutorial hull gives centre 4 km (or the safe radius if larger); bad forms `invalid_arguments` |
| T77 | 3 | Client: menu declarations and `set_items` tables | Menus resolve per kind with `{id}` filled; bad menus stop the load with a clear error; a line without a plain id has no menu |
| T78 | 4, 5 | Client: default layout, a LIST reply, pick Warp to → 0 m on the beacon | Sends `WARPTO beacon:1 AT 0m`; a bad pick names the labels |

## INC-010 · Ranges from the safe boundary, with distance units

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-09:
- "Yes we should take into account the 'safe' radius of an object. Some very precision manuvers might measure distances in meters so we can properly do a KEEP RANGE 8m works."
- The lead chose ranges measured from the safe boundary over ranges from the surface.

**Result (2026-12-09)**
- **What was built:**
  - `NavEngine.SafeRadiusKm` and `FromSafeKm`. GameSession converts each range to a distance between centres when it builds the order, and keeps the typed range on the order (`NavOrder.GivenKm`, saved with it).
  - `Plan` adds `safe_radius_added` to any order with a given range, and WARPTO `AT` uses the same rule; `radius_added` is gone.
  - Reports carry `centreKm` beside the range as given.
  - `GameSession.TryDistanceKm` parses `m`, `km` and `au` suffixes.
  - `ArriveToleranceKm` went from 0.01 to 0.001.
  - Client: ranges under 1 km show in metres everywhere the layout shows a range.
  - Five MAN pages and the server README were updated.
- **Tests changed:**
  - A range can no longer fall inside the safe radius, so three earlier refusals became impossible: T48's `ORBIT AT 0.01`, T65's `AT 0.1`, and T66's `AT 0.1`. T48 now gets `invalid_destination` from `GOTO 0 0 0` (the star's centre). T65 now checks that `AT 1m` is valid.
  - T65, T66 and T67 now expect the new note and message, and T65 the safe radius in the drop-out distance.
- **Mutation checks** (each file restored afterwards):
  - Dropping the safe radius from `FromSafeKm` made T63, T65, T66, T71 and T73 fail.
  - Parsing `m` as km made T72 (three cases) and T73 fail.
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc010" --results-directory Reports`: **client 14 of 14 and server 87 of 87 passed.** Results files: `Reports/inc010_net8.0_20261209173617.trx` and `…173720.trx` (local, git-ignored).
- **Real-host run** (Test environment, galmud-cli as TestUser1, red alert):
  - `WARPTO beacon:1 AT 30m` from about 400,000 km dropped out with the nav message. The beacon was then 330 m away: 0.3 km safe radius + 30 m.
  - `KEEP RANGE beacon:1 8m` reached `at_range` at 0.0 m/s. LIST then gave the beacon at 0.30800020 km, 0.2 mm from the target.
  - The Test server and database were then stopped.
- **Limitations:**
  - Braking is on the thrusters, so a KEEP RANGE from kilometres out takes minutes. T73 starts 22 m from the range for that reason; T71 covers the long approach in the engine.
  - Only a grid point (`GOTO <x> <y> <z>`) can now be inside a safe radius.
  - The first COURSE after LOGON can show phase `idle` until the first tick. This was seen on the Test server but not investigated (this increment did not change phase reporting at load).
  - The desktop client was not run; the course text was checked in tests and the CLI's output.

**Outcome.** Every range a player gives is a clearance beyond what collision avoidance keeps, so any positive range is flyable, down to metres.

**Acceptance criteria**
1. **Safe radius.** An object's safe radius is its radius + the ship's collision radius + the collision margin (0.2 km), the distance collision avoidance keeps between centres. Every range is measured from it:
   - WARPTO `AT`, GOTO `<target> R`, APPROACH `WITHIN`, KEEP RANGE, and ORBIT `AT`;
   - the defaults are unchanged (1 km beyond the safe radius).
2. **The nav computer says so.** Whenever a range is given, the order's `notes` has `safe_radius_added` (replacing INC-008's `radius_added`), and its `messages` has "Adding safe radius of destination object to the distance to correct destination." Reports show the range as given (`rangeKm`, `radiusKm`, `atKm`) and the resulting distance between centres (`centreKm`).
3. **Units.** A distance may carry a unit: `8m`, `1.5km` or `2au`. A bare number is km, as before. Bad units, and zero or negative distances, give `invalid_arguments`. This applies to every distance above and to GOTO `R<dist>` with a bearing. Grid coordinates stay in km.
4. **Metre precision.** Arrival tolerance (`arrived`, `at_range`) tightens from 10 m to 1 m. KEEP RANGE 8m on a stationary body holds within 1 m without collision avoidance acting.
5. MAN pages and the README describe ranges and units. Earlier tests still pass, updated where they assumed ranges from the centre.

**Excluded.** Units on speeds and grid coordinates. Changing the collision margin.

**Stop condition.** All tests pass, `KEEP RANGE <beacon> 8m` behaves on the Test server, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T71 | 1, 4 | Engine: KEEP RANGE 8 m beyond a 50 m body's safe radius, from 20 km out | `at_range` within 600 s, then within 2 m for 60 s (1 m when reported); outside the safe radius; no collision-avoidance warnings |
| T72 | 3 | Distance parsing | `8m`/`8M` = 0.008, `1.5km` = 1.5, `2au` = 2 AU in km, `5` = 5, `1e3m` = 1; empty, `m`, `km`, `0m`, `-8m`, `8mm`, `8 m`, `8pc`, `8e`, `NaN`, `Infinity` and overflowing values refused |
| T73 | 1–4 | Server, ship placed 0.33 km from the beacon: KEEP RANGE 8m, ORBIT AT 1.5km, APPROACH WITHIN 500m, APPROACH, GOTO R 2km, GOTO B10 P0 R10m, seven malformed distances, then KEEP RANGE 8m engaged | Ranges as typed, `centreKm` = safe radius + range, the note and message on each given range and none on the default; malformed ones `invalid_arguments`; `at_range` within 90 s |
| T74 | 2 | Client: nav feed with KEEP RANGE 8 m and ORBIT 1.5 km | Course window shows "range 8 m" and "at 1.5 km" |

## INC-009 · MAN: the in-game command manual

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-09 ("add a MAN command to get information on various commands with more detailed explanations so we can do things like MAN WARPTO").

**Result (2026-12-09)**
- **What was built:**
  - 19 pages in `Server/GalMud.Server/Manual/`, embedded in the server and loaded at start (`Protocol/Manual.cs`).
  - `GameSession.Verbs` is now the single list of command words: a word not in it is `unknown_command` before dispatch (the message now suggests MAN), and T68 checks that every word has a page and every page has a word.
  - In the default layout, a Manual window and button in the Command view.
- **Before the layout change,** T70 failed (no Manual window). The server tests were written with the code and first failed to compile, because `Manual.Parse` was internal; it is now public.
- **Mutation check:** adding a command word with no page (`DOCK`) made T68 fail. The file was then restored.
- **Final run** (after the WARPTO AT revision below): `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc009" --results-directory Reports`: **client 13 of 13 and server 64 of 64 passed.** Results files: `Reports/inc009_net8.0_20261209170415.trx` and `…170503.trx` (local, git-ignored).
- **Real-host run** (Test environment, galmud-cli):
  - `MAN WARPTO` and `MAN KEEP` filled the Manual window with their pages.
  - `MAN E` gave `unknown_topic` with "'E' could be: EMERGENCY STOP, ENGAGE."
  - The Test server and database were then stopped.
- **Limitations:**
  - The Manual window is on the Command view only. From another tab, MAN's page lands there and in the raw log.
  - The desktop client was not run; the window was checked in the CLI's output.

**Outcome.** A player can read, in the game, what every command does, how to use it, and what can go wrong, without the repository's docs.

**Acceptance criteria**
1. **Pages on the server.** One plain-text page per command, embedded in the server. Each page has a name, aliases where a command has several words for one thing (ACCEPT and CONFIRM under ENGAGE; UNSUBSCRIBE under SUBSCRIBE), a one-line summary, a usage line, "see also" topics, and a body. The body says what the command does, its options, an example, and the errors a player can meet. A malformed page stops the server at start.
2. **`MAN`** lists every topic with its summary, alphabetically.
3. **`MAN <topic>`** gives the page: `name`, `summary`, `usage`, `seeAlso` and `text`.
   - Topics are case-insensitive and may be several words (`MAN ALL STOP`). An alias finds its page.
   - A unique beginning finds its page (`MAN KEEP` finds KEEP RANGE).
   - Anything else gives `unknown_topic`, naming the closest topics if any start the same way.
4. MAN works before LOGON.
5. **Every command the server accepts has a page, and every page is about a real command.** A test holds the two in step.
6. **Client.** The default layout shows a page, or the list, in a Manual window in the Command view, with a Manual button.

**Excluded.** Pages for layout scripting, feeds and lore topics. Translations.

**Stop condition.** All tests pass, `MAN WARPTO` reads correctly in the CLI against the Test server, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T68 | 1, 5 | Server: the page set | Every page parses, with a summary, usage and body; every command word the server accepts has a page (by name or alias); every page's command word is accepted by the server (not `unknown_command`); every "see also" names a page |
| T69 | 2–4 | Server: MAN before LOGON | `MAN` lists the topics alphabetically with summaries; `MAN warpto`, `MAN ALL STOP`, `MAN KEEP` and `MAN confirm` find WARPTO, ALL STOP, KEEP RANGE and ENGAGE; `MAN NOPE` gives `unknown_topic`; `MAN E` (ENGAGE and EMERGENCY STOP) gives `unknown_topic` naming both |
| T70 | 6 | Client: the default layout given MAN replies | The Manual window shows the page (usage, text and see also), or the topic list |

## INC-008 · WARPTO: H-Space transit to an object

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-09 ("we need a WARPTO command to warp us to POIs"). The lead set the model (product.md, Piloting, H-Space transit):
- align, gain speed and spin up, with entry at any speed;
- no time scale in-system;
- 3 cool-EX charges with their own cooldowns;
- arrival at the safe standoff or at a stated range;
- 150 km minimum.

**Result (2026-12-09)**
- **Tests before code:** T63–T67 were written before the API existed. They could not compile, so they were not run before the code.
- **Mutation checks:** each was caught by a failing test, then reverted, and the file was checked to match the original byte for byte.
  - Spin-up ignored: T63 and T65 failed.
  - Alignment ignored: T63 failed.
  - Ships in transit still avoided: T65 failed.
  - No charge used: T63 and T65 failed.
  - Entry speed ignored: T63 failed.
  - T63 was first written with the nose 90° off the line, which the ship turns through inside the spin-up, so it could not catch a broken alignment check. It was split into an aligned start (tests the spin-up) and a reversed start (tests the alignment) before these checks.
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc008" --results-directory Reports`: **client 12 of 12 and server 62 of 62 passed.** Results files: `Reports/inc008_net8.0_20261209164626.trx` and `…164713.trx` (local, git-ignored). The client test project now copies `layouts/*.lua` to its output, as the server tests already did.
- **Real-host run** (Test environment, galmud-cli as TestUser1):
  - One session ran `ALERT RED`, `LIST` and `WARPTO 4` (the planet) and stayed connected 45 s. A second session sampled COURSE every 1.7 s:
    - `aligning`, spin-up 7.1 s left, not yet aligned;
    - then aligned, with the spin-up counting down to 0;
    - `in_transit`, with `transitLeftS` 3.6, then 1.9, then 0.2, and EX charges 2 of 3, the next in 178.6 s;
    - `arrived`, with no warp.
  - The main session's course window ended with "Phase: arrived" and "EX charges: 2/3, next in 145 s".
  - The Test server and its database container were then stopped. galmud-dev was left as it was.
- **Limitations:**
  - Scan hiding during a transit is tested only with two ships of one account in one system, which T66 sets up by SQL. The game does not yet put two players' ships in one system.
  - The desktop client was not run for this increment; the course box was checked by T67 and in the CLI's window output.

**Revision (2026-12-09, before acceptance).** The lead: "for the warpto command that should be the distance from the outer dimension of an object rather than based on it's center ... The nav computer should just state 'adding radius of destination object to the distance to correct destination'".
- `AT <km>` is now measured from the object's surface: the drop-out is the target's radius plus `<km>` from its centre.
- The order's `notes` gets `radius_added`, and every order reply now carries `messages`, the nav computer's words for each note. For this note it reads "Adding radius of destination object to the distance to correct destination."
- The default layout shows the messages in the status window.
- **Tests changed:**
  - T65: the invalid case is now `AT 0.1`, inside the collision margin of the surface. It also checks the surface geometry and that the note appears only with AT.
  - T66: `AT 0.1` is invalid; `AT 50` gives the note and the message.
  - T67: the status window shows the message.
- **Evidence:** the INC-009 final run above. On the Test server, `WARPTO 'Home I-a' AT 50` replied with the note and the message, and the status window showed "Nav: Adding radius of destination object to the distance to correct destination."
- **Open:** GOTO `R`, APPROACH `WITHIN`, KEEP RANGE and ORBIT `AT` still measure from the centre.

**Outcome.** A player can warp to any object they can name, watch the ship align, spin up, transit and drop out, and see the EX charges recover.

**Acceptance criteria**
1. **Hull data.**
   - The `hulls` table gains `spinup_s`, `ex_charges` and `ex_cooldown_s`. The tutorial hull gets 10 s, 3 and 180 s (ASSUMPTION; placeholders until hull engineering exists).
   - The server constant for clear-sky H-Space compression is 1.25 × 10⁷ (GalaxyGen11 calibration.md).
   - Ships save each charge's remaining cooldown, which pauses while the system is frozen, as simulated time does.
2. **`WARPTO <target> [AT <km>]`** is an order through the order pipeline (pending at green). The arrival point is fixed when the order is given: on the line from the target toward the ship, at the safe standoff (as APPROACH uses) or `<km>` from the target's centre. It is refused when:
   - the arrival point is not a valid destination: `invalid_destination`;
   - it is under 150 km from the ship: `warp_too_short`;
   - no cool-EX charge is ready: `no_ex_charge`, with `readyInS`.
3. **Aligning.**
   - The ship turns toward the arrival point and accelerates along the line, up to the order's speed (top speed by default), while the spin-up counts down. Collision avoidance acts as usual.
   - It enters H-Space once the spin-up is done and the nose is within 5° of the line.
   - A new order before entry cancels the warp, and no charge is used.
4. **Transit.**
   - Entering uses one charge, and that charge's cooldown starts.
   - The in-frame distance is the C-Space distance ÷ the compression. The ship starts at its speed along the line (0 if moving away), accelerates at the hull's acceleration up to its top speed, and slows to 0 at the end. If it enters too fast to slow in that distance, the transit takes 2 × distance ÷ entry speed.
   - While in transit:
     - the ship's position moves along the line in step with the in-frame distance covered;
     - it is outside C-Space: no collision avoidance acts on it or because of it, and other ships' scans and grid feeds do not show it;
     - every navigation order, ALL STOP and EMERGENCY STOP included, is refused with `in_transit`. ALERT still works.
5. **Drop-out.** The ship drops out at the arrival point, at rest, nose along the line. The phase becomes `arrived`, and the order then keeps station there.
6. **Reports.** COURSE and the `nav` feed carry:
   - `warp`: null, or `destination`, `phase` (`aligning` or `in_transit`), `spinupLeftS`, `aligned` and `transitLeftS`;
   - `exCharges`: `ready`, `total` and `nextReadyInS`.
7. **Client.** The default layout's course box shows the warp state and the charges.
8. Earlier tests still pass.

**Excluded.**
- Bookmarks, warping to coordinates or bearings, and ALIGN TO.
- Gates and docking.
- Interdiction, EX boiling and a maximum jump length, H-Space terrain, and EX drag.
- Fleet warps.

**Stop condition.** All tests pass, a real-host run shows a warp from the spawn to the planet with its phases, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T63 | 2–5 | Engine: WARPTO a body 400,000 km away, from rest | Enters H-Space only after ≥ 10 s and within 5° of the line; transit takes the formula's time (about 5 s, ± 1 tick); drops out at the standoff point at rest; `arrived`; one charge used, ready again after 180 s |
| T64 | 4 | Engine: the transit-time formula | From rest vs at 300 m/s: about 5.0 s vs 0.2 s for 400,000 km; 98 s vs 70 s for 1 AU (± 1 s) |
| T65 | 3, 4 | Engine: charges, cancelling and leaving C-Space | Three warps use three charges, and a fourth is refused until the first cooldown ends; a new order while aligning cancels the warp with no charge used; a ship parked on the path never makes collision avoidance act during the transit |
| T66 | 1, 2, 4, 6 | Server: hull columns; WARPTO at green then ENGAGE; COURSE during the warp; under 150 km; inside an obstacle; ALL STOP in transit; charges after a freeze | Columns and values present; `pending` then `aligning`, `in_transit`, `arrived`; `warp_too_short`; `invalid_destination`; `in_transit`; a used charge's remaining cooldown is saved and restored |
| T67 | 7 | Client: the default layout given `nav` pushes with a warp | The course box shows the warp phase and the charges |

## INC-007 · Flip and burn for emergencies only

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-09.
- Lead's decision: "flip and burn should be emergencies only or in response to the CAS."
- Lead's choice for what counts as an emergency: a new EMERGENCY STOP command. ALL STOP and every other order brake on the thrusters only.
- This answers the open question from INC-005: a planned GOTO does not flip and burn by choice. Whether yellow alert drops back after a flip stays open; it does not drop today.

**Result (2026-12-09)**
- **Before the change** (with only the `Emergency` flag added, so the tests compiled): T59, T60 and T62 failed. T61 passed, because the INC-005 engine flipped on any hard stop.
- **Defect found in INC-005 and fixed here.** Every saved order carried a second JSON `type` key holding the report name. An overriding `Type` property lost `[JsonIgnore]`, and the reader takes the second key. So a saved `APPROACH` order (`"type":"approach"`) could not be read back after a freeze or restart. `Type` is no longer serialized. The reader also accepts the names already written (`approach`, `emergency_stop`), so any approach order saved before this fix still loads. T62 now checks that every order type survives a round trip with one `type` key, and checks the legacy form.
- **Earlier tests adjusted for the decision:**
  - T40: ALL STOP now brakes on the thrusters, so it runs 605 s.
  - T49: its last case uses an emergency stop, and asserts the flip.
  - T37: HOLD after a 50 m/s push brakes on the thrusters before returning, so it runs 500 s.
- **Mutation check:** with the green-alert bypass removed, T62 failed ("Strings differ": pending instead of engaged). The file was then restored.
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc007" --results-directory Reports`: **client 11 of 11 and server 58 of 58 passed.** Results files: `Reports/inc007_net8.0_20261209151452.trx` and `…151518.trx` (local, git-ignored).
- **Not done:** no real-host run, and no Emergency stop button in the default layout. The command works from the command line.

**Outcome.** A flip and burn, with its automatic yellow alert, happens only when collision avoidance acts or the player orders an emergency stop.

**Acceptance criteria**
1. The engine flips and burns only when collision avoidance acted this tick or the active order is an emergency stop. A flip once started continues until the braking is done.
2. Every other order, ALL STOP included, brakes on the positional thrusters with the nose kept where it was, and leaves the alert as it is. A new order that points behind a moving ship first brakes on the thrusters, then turns and burns toward the destination.
3. `EMERGENCY STOP` comes to rest, flipping and burning when the thrusters are not enough.
   - It takes effect at once at any alert, because an emergency cannot wait for ENGAGE; its reply is `status: "engaged"`.
   - Its order type is reported as `emergency_stop`, and it survives being saved and reloaded.
   - `SPEED` after it gives `no_active_order`, as after ALL STOP.
4. A collision-avoidance flip still happens as in INC-005 (T49), and earlier tests still pass.

**Excluded.** Yellow alert dropping back after a flip; any change to collision avoidance or the braking law.

**Stop condition.** All tests pass, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T59 | 1, 2 | Engine: ALL STOP at 300 m/s, green | Never flips; facing kept; alert stays green; at rest within 0.3/0.0005 + 5 s |
| T60 | 2 | Engine: GOTO a point 20 km behind a ship moving at 300 m/s, no obstacles | Never flips (until the ship has stopped), alert stays green, arrives |
| T61 | 1, 3 | Engine: emergency stop at 300 m/s, green | Flips on the first tick; yellow alert; at rest within a 180° turn + 0.3/0.005 + 5 s; flip ended |
| T62 | 3 | Server: `EMERGENCY STOP` at green; `COURSE`; `SPEED 100`; `EMERGENCY`; order JSON round trip | `engaged` at once (no pending order); COURSE shows `emergency_stop`; `no_active_order`; `invalid_arguments`; the flag survives saving to JSON and reading back |

## INC-006 · Views and live feeds

**Status:** ACCEPTED by the project lead on 2026-12-10 ("accept all"), as built at commit e8aba5d (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-09.
- The lead asked for the client to be broken into views, with streaming data, and chose:
  - views are the renamed "screens";
  - the Navigation grid covers the local area around the ship;
  - it is shown as a plot and a table.
- This replaces the earlier INC-006 plan (pushed reports, command IDs, Navigation window). Command IDs are not needed yet (ADR 005).

**Result (2026-12-09)**
- **Before implementation:** server T50–T53 failed with `unknown_command` (no SUBSCRIBE); the client tests T54–T57 did not compile (24 errors, the API did not exist yet).
- **Mutation checks:** each was caught by a failing test and then reverted.
  - Auto-subscribe after LOGON disabled: T56 failed.
  - Pushes treated as replies: T55 failed.
- **Defect found in INC-005 and fixed here.** On the real host, an `ORBIT` approach set off collision avoidance (CAS warnings while closing on the orbit), because the inward approach was not paced by the thruster braking law. The radial approach is now `min((d−r)·0.1, braking speed)`. T35 now also asserts that an orbit approach gives no CAS warnings.
- **T29 adjusted:** the client end-to-end test now expects the two `SUBSCRIBE` commands the default layout sends after `LOGON`.
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc006" --results-directory Reports`: **client 11 of 11 and server 54 of 54 passed.** Results files: `Reports/inc006_net8.0_20261209144903.trx` and `…144929.trx` (local, git-ignored).
- **Real-host run** (Test environment, two desktop clients as TestUser1):
  - One client opened on `-View navigation`, ran `ALERT RED`, `LIST` and `ORBIT 1 AT 6`. The plot showed the ship and the beacon/contact, and the grid table and the course updated live: approaching at 122 m/s, CAS warnings 0.
  - The other opened on Command, ran `LIST` and `SCAN`. Its overview updated from the nav feed.
  - Screenshots: `Reports/inc006_navigation_view.png` and `Reports/inc006_command_view.png` (local, git-ignored). The server and clients were then stopped and checked gone.
- **Limitations:**
  - The screenshots were captured from the window, not from a person using the client.
  - Plot zoom (mouse wheel) was not exercised by any test or by the real-host run. NOT VERIFIED.
- **Open questions for the lead.** Current behaviour is kept until decided.
  - Should a planned GOTO flip and burn by choice, to arrive sooner? (Answered: no. See INC-007.)
  - Should yellow alert drop back to green on its own after a flip and burn? (Decided by the lead, 2026-12-10: yes, when the flip and burn is completed. See INC-022.)

**Outcome.** The desktop client is organised into views, one tab per bridge station. The server pushes live data, so the Navigation view shows the ship moving and distances changing in real time without polling.

**Acceptance criteria**
1. **Views.**
   - The desktop client shows the tabs Command, Navigation, Tactical, Engineering, Operations and Options.
   - A layout assigns its windows and buttons to one of the five ship views (`view = "navigation"`; the default is `command`).
   - A view with nothing in it says so.
   - **Options** is built into the client, not the layout: connection, layout file, and whether feed messages appear in the raw log (off by default).
   - The raw log and the command line are shared by every view.
   - `--view <id>` opens on that view, so one device can show one station.
2. **Feeds (server).**
   - `SUBSCRIBE <feed>` and `UNSUBSCRIBE <feed>`, per connection.
   - Feed `NAV` carries the ship's fix and the `COURSE` fields.
   - Feed `GRID` carries Channel 1 objects and passive contacts. Each has its live range, bearing, pitch, position relative to the ship (km, grid axes) and closing speed, and uses the connection's `LIST` and `SCAN` indexes.
   - Pushes arrive about 5 times a second. A push has `feed` and never `cmd`. Replies stay in order, and other connections are not affected.
3. **Feeds (client).**
   - A layout declares the feeds each view uses: `view{ id = "navigation", feeds = { "nav", "grid" } }`.
   - After a successful `LOGON`, the client subscribes to every declared feed.
   - `on_feed("<feed>", function(msg) ... end)` receives the pushes.
4. **Plot window.**
   - `window{ kind = "plot" }` and `set_plot(id, { range_km = ..., points = { { x =, y =, label =, style = } } })`.
   - A top-down view of the grid plane, centred on the ship, with range rings.
   - The mouse wheel zooms it. Zoom is presentation only, so the client owns it.
5. **Default layout.**
   - **Command:** ship, alert, order, phase, speed, hull stress and last result, with macro buttons.
   - **Navigation:** the local plot, a live table of objects (range, bearing, closing speed), and the course, with buttons for COURSE, HOLD, ALL STOP and ENGAGE.
   - **Tactical, Engineering and Operations:** empty for now.
6. **`galmud-cli --wait <s>`** keeps the connection open for that long after its commands, feeding pushes to the layout, then prints the windows. Agents can then test streaming.
7. Earlier tests still pass.

**Excluded.**
- Granting views to delegates, and storing layouts on the server.
- Indexes shared across consoles.
- Command IDs.
- Content for Tactical, Engineering and Operations.
- A 3D or system-wide plot.
- Numbered private channels.

**Stop condition.** All tests pass, a real-host run shows the views and a moving ship on the Navigation plot, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T50 | 2 | Server: SUBSCRIBE NAV while orbiting at red | ok; at least 5 `nav` pushes within 2 s, with the position changing between them; no push has `cmd` |
| T51 | 2 | Server: LIST, then SUBSCRIBE GRID | `grid` pushes list the beacon under its LIST index with range, bearing, pitch, relative km and closing speed, and the derelict's contact; the beacon's range changes while the ship moves |
| T52 | 2 | Server: 20 commands while subscribed to both feeds; UNSUBSCRIBE; bad feed; not logged on | Every reply matches its command; no pushes after UNSUBSCRIBE (once in-flight ones drain); `unknown_feed`; `not_logged_on` |
| T53 | 2 | Server: two connections as one user, only one subscribed | Only the subscribed connection receives pushes |
| T54 | 1 | Client: layout with views | Windows and buttons sit in their declared views; the default is `command`; an unknown view fails to load with a clear error; views report which feeds they declare |
| T55 | 3 | Client: fake server pushes between replies | `on_feed` handlers get the pushes; every reply still reaches its own command; pushes are logged as feed entries |
| T56 | 3 | Client: LOGON ok, then LOGON failing | After the ok logon the client sends SUBSCRIBE for each declared feed, once; after a failed logon, none |
| T57 | 4 | Client: `set_plot` | The plot model holds range and points; a point without x or y is an error |
| T58 | 5, 6 | End to end: default layout against the real server, as a moving ship | Command view shows the alert and order; Navigation table lists the beacon with a changing range; the plot has the ship and the beacon |

## INC-005 · Simulation, hull data and navigation orders

**Status:** ACCEPTED by the project lead on 2026-12-09, as built at commit 02c825a (positional thrusters and flip and burn included). Authorized by the project lead on 2026-12-09 (first half of the agreed split; INC-006 adds pushed reports and the Navigation window).

**Result (2026-12-09)**
- Code:
  - `Data/Schema002.sql`: the hulls table and the new ship columns.
  - `World/HullSpec.cs`, and helpers in `World/Vec3.cs`.
  - `Simulation/`: `NavOrder`, `SimState`, `NavEngine`, `SimStore`, `SimulationHost` and `OrderPipeline`.
  - Live positions in `WorldStore`. The new commands in `GameSession`. Presence ends when the connection closes (`WebSocketEndpoint`).
  - Tests: [Inc005EngineTests.cs](../Server/GalMud.Server.Tests/Inc005EngineTests.cs) (T35–T41, no database) and [Inc005Tests.cs](../Server/GalMud.Server.Tests/Inc005Tests.cs) (T42–T48).
  - The test host can add test-only services. Protocol: [Server/README.md](../Server/README.md). Design: ADR 004 and "Order pipeline and simulation" in architecture.md.
- **Before implementation:**
  - Engine tests against a stub engine: all 7 failed.
  - Integration tests before the commands were wired in: T43–T48 failed and T42 passed. The schema was already in place, as intended.
- **Changes to earlier work:**
  - The INC-002 test fixture inserted ships with hull `test`. It now uses `tutorial`, because ships must reference an existing hull.
  - Orders are read back by their `type` field, because PostgreSQL `jsonb` reorders keys and .NET 8 reads a type discriminator only when it comes first. T47 covers the round trip.
- **One test defect fixed:** T47 first required the saved position to differ from the last report. The connection closed within one tick of that report, so the two can be equal. T47 now checks that the save is within 5 m of the last report, which rules out an older periodic save, and that the ship resumes within 5 m of the save.
- **Final run:**
  - `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors.
  - `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc005" --results-directory Reports`: **client 7 of 7 and server 48 of 48 passed.**
  - Results files: `Reports/inc005_net8.0_20261209140625.trx` and `…140641.trx` (local, git-ignored).
  - The INC-005 tests also passed 3 runs in a row.
- **Real host, Test environment:**
  - A desktop client as TestUser1 kept the system active. `galmud-cli` sent `ORBIT 1 AT 10` (the beacon) at green alert. The reply was `pending` at 158 m/s, the default orbit speed for 10 km. `COURSE` showed it pending, and `ENGAGE` engaged it.
  - Polled every 15–20 s: phase `approaching`, then `orbiting`. The range went 19.5 → 16.2 → 12.4 → 10.76 → 10.05 → 10.006 → 10.001 km at 158.1 m/s. Bearing and pitch kept changing (the coverage orbit). Collision avoidance stayed off, and hull stress stayed at 0.
  - After the desktop client was closed, two scans 15 s apart differed by 0.03° of bearing, against about 13° if the system had kept running. The server log showed it activating and freezing for each connection, with no errors.
  - The Test server and database were stopped afterwards; the data is kept. The owner's `galmud-dev` container was not touched. It had already exited 38 minutes before this run.

**Revision: braking power (2026-12-09, at the project lead's request)**
- What changed:
  - `Data/Schema003.sql` adds `hulls.braking_m_s2`. The tutorial hull's value is 2.5 m/s², a placeholder (ASSUMPTION) at half its acceleration.
  - `HullSpec.BrakingMs2` holds the value.
  - `NavEngine`: thrust against the direction of travel is limited by braking power, and arrivals, ALL STOP and collision avoidance plan their stops with it.
- T40's limit now follows from braking power. T42 checks the new column. T49 is new: it failed against the old engine.
- **Mutation check:** with collision avoidance planning on acceleration instead of braking power, T49 failed. The ship came within 1 m of the other ship. The code was then restored.
- **Final run:** 0 warnings. **Client 7 of 7 and server 49 of 49 passed** (`Reports/inc005b_net8.0_20261209141302.trx` and `…141317.trx`).
- **Real host:** the Test database, kept at version 2, migrated to version 3 on startup. The hull read 5 m/s² acceleration and 2.5 m/s² braking. The saved orbit resumed. `ALERT RED` then `ALL STOP` engaged at once. The server log showed no errors.

**Revision: positional thrusters and flip and burn (2026-12-09, at the project lead's request)**

This replaces the braking-power revision above.
- **Design:**
  - Positional thrusters give 1/10 of the main drive's thrust and push in any direction. The main drive pushes only along the ship's facing.
  - Planned stops brake on the thrusters, with the nose kept forward.
  - Flip and burn is chosen from the collision data: when the thrusters cannot stop in time, the ship turns and burns its main drive against its motion. So does an order needing a hard stop, such as ALL STOP.
  - Starting a flip and burn puts the ship at yellow alert at once. Red is not lowered.
- **Code:**
  - `Schema004.sql` renames `braking_m_s2` to `thruster_m_s2`, set to acceleration ÷ 10 (0.5 m/s² for the tutorial hull).
  - `NavEngine` gets the facing-bound main drive and the flip-and-burn decision.
  - `ShipState.FlipAndBurn`, reported by `COURSE` as `flipAndBurn`.
- **Tests:**
  - T49 was rewritten. T40's limit is now a 180° flip plus the main-drive burn. T42 checks `thruster_m_s2`.
  - Against the old engine, T40, T49 and T37 failed.
  - First run against the new engine:
    - A planned arrival flipped for its last few metres. Where the square-root braking law hands over to the linear one, the needed deceleration peaks at 2c²·b, which is 1.28 × thrusters when c = 0.8. c is now 0.6, a 0.72 peak.
    - Two tests then needed longer runs, because thruster-paced stops are slower. A 5 km GOTO takes about 4 minutes, and a thruster stop from 300 m/s is paced over about 250 km.
- **Mutation check:** without the yellow-alert step, T49 failed. The code was then restored.
- **Final run:** 0 warnings. **Client 7 of 7 and server 49 of 49 passed** (`Reports/inc005c_net8.0_20261209142223.trx` and `…142239.trx`). The server suite also passed twice before that.
- **Real host, Test environment:**
  - The database migrated from version 3 to version 4 (hull: 5 m/s² main drive, 0.5 m/s² thrusters).
  - The ship was orbiting at 155 m/s at green. `ALL STOP` was pending, then `CONFIRM`.
  - On the next poll: `flipAndBurn: true`, alert yellow, 85.9 m/s. Then 2.1 m/s, then stopped. `flipAndBurn` cleared and the alert stayed yellow.
  - A COURSE in the same connection right after CONFIRM still showed green, because the switch happens on the next tick (within 50 ms).
  - The server log showed no errors. Afterwards everything was stopped and the data kept.

**Limitations**
- The alert stays yellow after a flip and burn ends. Lowering it is the player's call.
- Planned stops on thrusters are slow: about 250 km and 14 minutes from 300 m/s.
- Simulated time is checked only against itself: engine tests step the engine directly, and the real host was checked by polling, not timed against a clock.
- Collision avoidance stops a ship in front of an obstacle dead ahead; it does not plan a way around it. Debris fields are excluded.
- A pending order is not saved, so it is lost when the system freezes. A ship added to the database while its system is active is not simulated until the system next activates.
- The XO legality stage is tested only with a test-only rule; home systems have no rules.

**Outcome.** Ships move. A Warden can order the tutorial ship to orbit the derelict, approach, keep range, go somewhere, hold or stop. Orders pass through the XO and, at green alert, wait for confirmation. The server simulates active home systems at 20 ticks per second within each hull's stored limits, and collision avoidance never lets a ship hit anything. Status is read by polling `COURSE`.

**Acceptance criteria**
1. **Hull data:** a `hulls` table holds static performance per hull (top speed, main-drive acceleration, positional thrusters, turn rate, collision radius, LIDAR complexity). The tutorial hull uses placeholder values (ASSUMPTION): 300 m/s, 5 m/s², 0.5 m/s² thrusters (1/10 of the main drive), 10°/s, 50 m, 10%. Braking was revised at the project lead's request on 2026-12-09. Planned stops brake on the thrusters. Flip and burn is used when the collision data, or an order such as ALL STOP, needs more, and it raises the alert to yellow.
2. **Simulation:** fixed 20 ticks per second, in memory, for each system whose player is present. State is saved about once a second and when the system freezes. A home system freezes when its player has no connection, and resumes, orders included, when the player returns.
3. **Orders:** `ORBIT <target> AT <km> [SPEED <m/s>]`, `APPROACH <target> [WITHIN <km>]`, `KEEP RANGE <target> <km>`, `GOTO <target> [R <km>]`, `GOTO B<deg> P<deg> R<km>`, `GOTO <x> <y> <z>` (grid, km), `HOLD`, `ALL STOP`, `SPEED <m/s> [OVERRIDE]`. A target is a `LIST`/`SCAN` index or a name.
4. **Order pipeline**, in this order:
   - Grants: the owner only, for now.
   - XO legality: a rule list, empty for home systems, which may refuse an order with a reason.
   - Alert gate: at green, an order is pending until `ENGAGE`, `ACCEPT` or `CONFIRM`, from any of the player's connections. It expires after 60 seconds of simulated time, and a new order replaces it. At yellow or red, orders take effect at once.
   - Plan: an impossible destination is refused as "not a valid navigation destination", with no reason given.
   - Execution.
5. **Limits:** speed above the hull's top speed needs `OVERRIDE`. Without it, the speed is capped and the reply says so. Running above top speed adds hull stress over time. What stress damages is designed later.
6. **Coverage orbit:** a powered orbit at the ordered radius and speed whose plane keeps shifting, so over several orbits the ship passes over all sides of the target.
7. **Collision avoidance:** a ship never comes closer to another ship or a body than the sum of their collision radii plus a margin, whatever it is ordered to do. When collision avoidance acts, `COURSE` reports it, without the cause.
8. **Reports:** `COURSE` gives the alert status, the active and pending orders, the phase, speed, facing, the collision-avoidance state and hull stress. `ALERT GREEN|YELLOW|RED` sets the alert. `WHERE`, `LIST` and `SCAN` show live positions.
9. Earlier tests still pass.

**Excluded.** Pushed reports and the Navigation window (INC-006), jumps and gates, manual burns, named patterns, transit corridors, debris fields, what hull stress damages, officer skill and delay, grants beyond the owner, LIDAR coverage.

**Stop condition.** All tests pass, a real-host run shows the tutorial orbit, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T35 | 6 | Engine: orbit a point at 12 km and 100 m/s, from 20 km | Within 0.15 km of 12 km and 100 m/s (±2) after it settles |
| T36 | 6 | Engine: 10 orbits | The ship's direction from the target has reached both signs, beyond ±0.5, on every axis |
| T37 | 3 | Engine: GOTO a point 5 km away, then HOLD after a push | Arrives within 10 m at under 1 m/s; HOLD returns to the anchor point |
| T38 | 7 | Engine: GOTO a point whose straight path runs through another ship | Distance never below the collision bound; collision avoidance reported at least once |
| T39 | 5 | Engine: SPEED 400 without and with OVERRIDE | Capped at 300 with no stress; with OVERRIDE reaches 400 and stress rises |
| T40 | 3 | Engine: ALL STOP from 300 m/s | At rest within a 180° flip plus the main-drive burn plus 5 s (83 s for the tutorial hull) |
| T41 | 4 | Plan: orbit inside the target's bound; GOTO into a body | Both refused as invalid destinations |
| T49 | 1, 7 | Engine: thrusters and flip and burn | Thrusters are 1/10 of the main drive. A GOTO arrives without overshooting, without turning, and at green. At top speed 400 km from a ship ahead, collision avoidance stops on the thrusters without flipping. 25 km from a ship ahead, it flips and burns, goes to yellow at once, and stops short. Before the flip completes only the thrusters brake, and red alert stays red |
| T42 | 1 | Hull table | The tutorial hull has the placeholder values; every ship's hull exists |
| T43 | 4, 8 | Green alert: ORBIT the beacon, wait, ENGAGE | Pending and not moving; after ENGAGE, engaged and moving; COURSE shows the orbit |
| T44 | 4 | A second connection confirms; ACCEPT and CONFIRM; nothing pending | Accepted from either connection; `no_pending_order` when nothing waits |
| T45 | 4, 8 | ALERT RED, then an order | Engaged at once |
| T46 | 4 | A test-only XO rule refusing ORBIT | `order_refused` with the reason; nothing pending |
| T47 | 2 | Moving at red alert, every connection closed, then reconnect | Position saved and frozen while away; order still active on return, and the ship moves again |
| T48 | 3, 4 | Unknown target, bad arguments, orbit at 0.01 km | `unknown_target`, `invalid_arguments`, `invalid_destination` without a cause |

## INC-004 · Built-in test users and multi-client connections

**Status:** ACCEPTED by the project lead on 2026-12-09, as built at commit 192c132 (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-09.

**Result (2026-12-09)**
- Code:
  - `Accounts/TestUsers.cs`: seeding.
  - `AccountStore.ExistsAsync`: a check before hashing, so restarts stay fast.
  - `Program.cs`: seeding after migration.
  - `appsettings.Development.json` and `appsettings.Test.json`.
  - The desktop client's `--run` option.
  - `-As` and `-Run` in `launchclient.ps1`.
  - Tests: [Server/GalMud.Server.Tests/Inc004Tests.cs](../Server/GalMud.Server.Tests/Inc004Tests.cs). The test host can now set the environment and override settings.
- Seeding is allowed only in Development and Test (an allowlist), so Staging or a misspelled environment is refused too, not only Production.
- **Before implementation:** all 5 new tests failed for the expected reasons: logons were refused because the users did not exist, and Production did not refuse to start. The other 36 passed.
- **One test defect fixed:** T30 counted every ship with hull `tutorial`. The derelict is a broken tutorial ship, so the count doubled. It now counts owned ships only.
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental` gave 0 warnings and 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc004" --results-directory Reports`: **client 7 of 7 and server 34 of 34 passed.** Results files: `Reports/inc004_net8.0_20261209132612.trx` and `…132623.trx` (local, git-ignored).
- **Real host, Test environment:**
  - The server log showed "Test users: 10 created, 0 already present".
  - `launchclient.ps1 -As TestUser3 -Cli WHERE, SCAN` logged on (password shown masked) and found `contact:1` at 20 km.
  - 4 desktop clients were opened with `-As TestUser1`, each with a different `-Run` command (WHERE, LIST, SCAN, LIST CHANNEL 0). Their windows were captured with `PrintWindow`. All four were on ship 2, and each showed only its own result: the Ship details, 7 Channel 1 objects, `contact:1` at 20.0 km, and the `channel_restricted` refusal. Each raw log showed `LOGON TestUser1 ********`, so **masking is now also observed on screen** (an INC-003 limitation).
  - Afterwards the clients were closed and the Test database deleted. The owner's `galmud-dev` was not touched.

**Limitations**
- The 4 desktop clients were started one after another, so their commands were not exactly simultaneous. Truly concurrent traffic is covered by T32 and T33 on the in-memory test host.
- An account registered by hand under a test-user name before seeding keeps its own password.

**Outcome.** Development and Test servers always have 10 known test accounts. Several clients connected as the same user at once are tested early, automatically and on a real host, so later work on the console model (product.md, LCI) starts from a proven base.

**Acceptance criteria**
1. When the setting `GalMud:TestUsers:Enabled` is true, the server creates `TestUser1` to `TestUser10` on startup, if missing, each with a normal home system and tutorial ship. All share the password in `GalMud:TestUsers:Password`. A restart creates nothing new.
2. The setting is on in `appsettings.Development.json` and `appsettings.Test.json` only. **In Production the server refuses to start if it is on.** The test password is a known, committed value: it protects nothing and must never be used on a reachable server.
3. One user may be connected from several clients at once. Each client gets the reply to its own command, never another client's, even when commands are sent concurrently.
4. Clients can act without typing. `launchclient.ps1 -As TestUserN` logs on as a test user. The desktop client and `galmud-cli` accept commands to run once connected (`--run` and `-Run`).
5. Server and client tests still pass.

**Excluded.** Shared state between a user's clients (shared `LIST` numbers, pushed events, channel subscription): that is the console model, a later increment. Today each connection has its own numbering.

**Stop condition.** All tests pass, the real-host multi-client check has run, and the docs and handoff are updated.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T30 | 1 | Start a server with test users enabled, twice | `TestUser1`..`TestUser10` exist once each, each in its own home system with a tutorial ship, and each can log on with the configured password |
| T31 | 2 | Start in Production with test users enabled | Startup fails with an error naming the setting. In Development with the setting off, no test user is created |
| T32 | 3 | TestUser1 on 4 connections: log on concurrently, then send WHERE, LIST, SCAN and LIST CHANNEL 0 at the same moment | Each connection gets the reply for its own command, all for the same ship |
| T33 | 3 | 4 connections as TestUser1, 25 rounds of mixed commands each, all concurrent; then one disconnects | Every reply matches its own command; the remaining 3 keep working |
| T34 | 1, 3 | All 10 test users connected at once, each scanning | Each sees one contact (its own derelict) at 20 km |

## INC-003 · Desktop reference client (minimal)

**Status:** ACCEPTED by the project lead on 2026-12-09, as built at commit 8aa652c, the launch scripts included (later changes are recorded with their own increments). Authorized by the project lead on 2026-12-09.

**Result (2026-12-09)**
- Code: [Client/](../Client) (core, desktop app, `galmud-cli` runner, default layout, client tests) and [Server/GalMud.Server.Tests/Inc003Tests.cs](../Server/GalMud.Server.Tests/Inc003Tests.cs) (T29). Usage: [Client/README.md](../Client/README.md). Stack decision: ADR 003. The client projects were added to `Server/GalMud.sln`, so the existing check command now runs both suites.
- **Test order:** the core was written before its tests, so there is no failing-first run. Instead, three deliberate breaks were made in the core (sandbox removal disabled, the `*` handler skipped, password masking disabled). Each was caught: T22, T25 and T27 failed, and so did T29. The code was then restored.
- **Defects found by the tests and fixed:** JSON integers reached Lua as floats (a C# `?:` between `long` and `double`), and errors from API calls showed NLua's generic wrapper text instead of their message.
- **Final run:** `dotnet build Server/GalMud.sln --no-incremental`: 0 warnings, 0 errors. `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=inc003" --results-directory Reports`: **client 7 of 7 and server 29 of 29 passed.** Results files: `Reports/inc003_net8.0_20261209121103.trx` and `…121111.trx` (local, git-ignored).
- **Real host, runner:** with Kestrel on 127.0.0.1:5200 and a fresh postgres:16-alpine, `galmud-cli` ran REGISTER, LOGON, WHERE, LIST, SCAN and LIST CHANNEL 0 and exited with 0. Passwords showed as `********`. The windows were filled by the default layout: Ship showed Tutorial Vessel, Channel 1 the 7 objects with the beacon "(unidentified)" at 20.0 km, Contacts `contact:1` at 20.0 km, and Status the Channel 0 refusal.
- **Real host, desktop app:** launched against the same server; it connected on start. The MVP sequence was driven through Windows UI Automation: text set in the command box, then the Send, Where, List and Scan buttons invoked. Screenshots showed the windows filled as above and the raw log showing each command and reply. From the first screenshot, list rows were cut off and too widely spaced; rows were then made compact and lists scroll sideways, and a second screenshot confirmed the fix. Afterwards the client, server and container were stopped and checked gone.

- **Launch scripts (added 2026-12-09, at the project lead's request).** `launchserver.ps1` and `launchclient.ps1` at the repo root manage the dev setup, with `-Environment Development|Test` isolating server port, database container and data. Checked by hand on the Test environment:
  - Creating the database container and starting the server in the background. The server log showed "Hosting environment: Test".
  - `-Status`.
  - The CLI path: REGISTER, LOGON, SCAN found `contact:1` at 20.0 km.
  - A restart stopping the previous server's `dotnet` and server processes.
  - The data surviving the restart: REGISTER of the same name returned `name_taken`.
  - A desktop client started with `--url ws://127.0.0.1:5201/ws`, listed by `-Status` and closed by `-Stop`.
  - `-Stop -Database`, then `-ResetDatabase`, which removed the container and its volume.

  The Development environment was not started, so that the owner's `galmud-dev` database is created by the owner's own first run. Fixed during the check: Windows PowerShell 5.1 treated docker's stderr as a fatal error.

**Limitations**
- Password masking was tested in the core (T27, T29); on screen it was not observed, because UI Automation does not expose the log text. The app shows the same log entries the tests check.
- The desktop app itself has no automated tests; it was checked by the run and screenshots above. It holds no game logic.
- Avalonia 12's analyzers and XAML generators need a newer compiler than the .NET 8.0.400 SDK, so they do not run (warning CS9057 is suppressed in the app project with a comment). The app builds its UI in code, so nothing is lost; a newer SDK would remove the suppression.
- A layout script's memory use is not limited (ADR 003). Layouts are local files; storing them on the server is excluded.
- The window grid is fixed at 2 columns and the window size is not remembered.

**Outcome.** A desktop client that connects to the server, lets the player register and log on, shows every command and raw JSON reply, and presents replies through a Lua layout with windows and macro buttons. It is the user acceptance test interface from now on. A command-line runner uses the same core, so automated tests and agents exercise the same code.

**Acceptance criteria**
1. Stack per ADR 003: Avalonia 12.2.1 app, NLua 1.7.9 layout scripts, UI-free core library, command-line runner.
2. The client connects to a server URL (default `ws://127.0.0.1:5200/ws`), sends one command at a time and shows each reply.
3. A raw log panel shows every command sent and every reply received, exactly as received. The only change: in `REGISTER` and `LOGON` the password is shown as `********`.
4. A Lua layout declares windows (text or list), macro buttons (label and a fixed command) and handlers per reply type. The default layout has Ship, Channel 1, Contacts and Status windows and Where, List and Scan buttons.
5. Layout scripts are sandboxed: no `os`, `io`, `package`, `require`, `load`, `loadfile`, `dofile`, `debug` or `luanet`. A script that runs too long is stopped, the error is shown in the log, and the client keeps working. An error in a handler is shown in the log and does not affect later replies.
6. Run through the core against the real server, the default layout shows the tutorial ship in Ship, and the derelict at 20 km in Contacts after SCAN.
7. Server tests still pass.

**Excluded.** Layouts stored on the server, several consoles per session, channel subscription, pushed messages, layout editing in the client, themes, saved settings, installers and TLS.

**Stop condition.** All tests pass, the GUI starts and runs the MVP sequence, and the docs and handoff are updated. Then the project lead runs the acceptance test through the GUI.

### Test cases (proposed; the automated tests are the canonical steps)

| ID | Criterion | Case | Expected |
|---|---|---|---|
| T22 | 5 | Look up each removed global from a layout | All are nil |
| T23 | 5 | Layout with `while true do end` at load, and a handler that loops | Load fails with a time-budget error; the looping handler is stopped and reported; the next reply is still handled |
| T24 | 4 | Layout declares 2 windows and 2 buttons | The model holds them in order, with kind, title, label and command |
| T25 | 4 | A reply routed to the handler for its `cmd` | The handler's `set_text` and `set_items` change the windows |
| T26 | 5 | A handler raises an error | The log shows the error; the next reply is handled normally |
| T27 | 3 | REGISTER and LOGON sent | The log shows the name and `********`, never the password; other commands are logged unchanged; replies are logged byte for byte |
| T28 | 4 | Pressing a macro button | Its exact command is sent |
| T29 | 6 | Core with the default layout against the real server: REGISTER, LOGON, WHERE, LIST, SCAN | Ship shows "Tutorial Vessel"; Channel 1 lists 7 objects; Contacts shows 1 contact at 20 km |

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
