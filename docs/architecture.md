# GalMud: Architecture

Status: design record. Nothing described here has been built yet. The decisions below were approved by the project lead in conversation on 2026-12-08. The "Approach" subsections are proposals (JUDGMENT) and are not yet confirmed.

Intent and premise: [product.md](product.md).

## ADR 001 · PostgreSQL backend, territories imported from GalaxyGen11

**Context.** GalaxyGen11 writes one SQLite file per territory. Each file is immutable, identified by `territory.id` (the lowercase SHA-256 of the seed), and records `PRAGMA application_id = 1194406193`, `user_version = 1` and model `CHJ-1`. GalaxyGen11 leaves loading the data into the game to the game itself, and gives `(territory.id, local ID)` as the portable identity. Source: GalaxyGen11 `docs/dataDictionary.md` and `docs/architecture.md` (ADR 001).

**Decision.** The server uses standard PostgreSQL. Each territory is imported into GalMud's own database. The game does not read the SQLite files at runtime.

**Alternatives considered.** Reading SQLite snapshots directly (rejected by the project lead). Other database products may be tested later.

**Consequences.** GalMud owns an import step and a Postgres schema for territory data. Campaign state lives in Postgres alongside the imported map.

**Owner.** Idgarad Lyracant (project lead). **Status.** Decided; not implemented.

### Approach (proposed, JUDGMENT)

- One shared set of territory tables. Every table carries `territory_id`, and keys are `(territory_id, local_id)`. Campaign tables reference territory rows through foreign keys.
- Imported territory data is read-only after import. The import runs as a single transaction. Database privileges stop the game server from writing to it.
- Before importing, the importer checks `application_id`, `user_version`, a supported model version and that `territory.id` = SHA-256(seed). Re-importing a territory that is already present changes nothing. Run GalaxyGen11's pre-check on the file first.
- SQLite `REAL` maps to Postgres `double precision`. Postgres `real` is too imprecise.
- A campaign records which territory it uses and that territory's model version, so a later change to the generator cannot alter a running season.

## ADR 002 · C# / .NET 8 server

**Context.** A server stack was needed for the MVP. Requirements: work with PostgreSQL, serve JSON over WebSocket, composite camera images (see Sensing), and reuse GalaxyGen11's code later (that project is .NET 8).

**Decision.** The server is ASP.NET Core on .NET 8 (C#). PostgreSQL is reached through Npgsql. Clients connect over WebSocket. They send text commands and receive JSON.

**Alternatives.** Rust: leaner and faster for simulation, but it would mean rewriting GalaxyGen11's physics and territory code. Not chosen for now.

**Consequences.** One language across GalMud and GalaxyGen11. The .NET 8 SDK is required to build. The tests need Docker, which runs a throwaway PostgreSQL through Testcontainers.

**Owner.** Idgarad Lyracant (project lead). **Status.** Approved by the project lead on 2026-12-08.

## ADR 003 · Desktop reference client: Avalonia and NLua

**Context.** The reference client is the desktop client and the user acceptance test interface (product.md, LCI). Its look is customised with Lua layout scripts, which players will share, so a script must be unable to reach files, the OS or the network, and must not be able to hang the client.

**Decision.** The client is a C# / .NET 8 desktop app built with **Avalonia 12.2.1**. It runs layout scripts with **NLua 1.7.9**, which wraps native Lua 5.4 through KeraLua. The client is split into a UI-free core library (connection, raw log, Lua host, window model), a thin Avalonia app, and a command-line runner that executes commands through the same core and prints the results, for automated and agent testing.

**Evidence.** NuGet, checked 2026-12-09: Avalonia 12.2.1 was published 2026-12-01 and targets net8.0 and net10.0; NLua 1.7.9 was published 2026-05-01; LuaCSharp 0.5.8 was published 2026-10-25. A spike (`.ai/claude/spikes/spike-nlua`, not kept in the repo) showed that NLua can remove `os`, `io`, `package`, `load`, `debug` and `luanet` from a state, stop `while true do end` with a debug-hook time budget (stopped at 201 ms against a 200 ms budget), and keep the state usable afterwards.

**Alternatives.**
- **LuaCSharp 0.5.8:** pure managed Lua 5.2, active. Not chosen because it is pre-1.0 and its API has changed between minor versions. Reconsider if native code becomes a problem.
- **MoonSharp:** the last stable release is from 2016; 3.0 is a beta. Not chosen.
- **WPF:** Windows only. Not chosen, so the client can later run on other desktops.

**Consequences.** One language across the server and the client. NLua ships native Lua binaries, one per platform. A layout script's run time can be capped, but **its memory cannot be** (JUDGMENT: acceptable for a client-side script that only formats data; revisit before layouts are shared through the server). Lua in this client is presentation only: layout scripts cannot send commands. Macro buttons hold fixed command strings.

**Owner.** Idgarad Lyracant (project lead). **Status.** Decided under the INC-003 authorization, 2026-12-09.

## ADR 004 · In-memory simulation at 20 ticks per second

**Context.** Ships must move continuously (product.md, Piloting). Until INC-004 every command read the database, which cannot carry motion at 20 ticks per second.

**Decision.**
- **Where the simulation runs.** A hosted service runs one fixed-step loop: 20 ticks per second, with dt = 50 ms of simulated time per tick. Each active system is held in memory.
- **When a system is active.** A system becomes active when a player connection attaches to a ship in it. Its ships and bodies are loaded from the database at that point. It freezes, after being saved, when the last connection leaves. Simulated time stops while a system is frozen.
- **Saving.** Changed ships are saved about once a second, on freezing, and on shutdown. The active order is saved as JSON, so it survives freezing and restarts. A pending order is not saved: it is meant to expire.
- **Motion model.** A point mass with velocity, plus a facing direction.
  - Each tick, an order produces a desired velocity, capped at the ordered speed.
  - The ship changes velocity towards it. Positional thrusters push in any direction without turning the ship. The main drive pushes only along the facing, and fires once the ship points within about 25° of where the push is needed.
  - While the thrusters are enough, the ship keeps its heading. Otherwise it turns towards the needed push at the hull's turn rate.
  - Planned stops (arrivals, and collision avoidance with room to spare) are paced for the thrusters alone. When more is needed against the direction of travel, the ship flips and burns, and the alert goes from green to yellow. This happens only in an emergency: when collision avoidance acts and the thrusters leave no room, or for an EMERGENCY STOP (INC-007). Any other braking against the direction of travel, ALL STOP included, uses the thrusters with the nose kept; a flip once started finishes its braking.
  - Above top speed, hull stress grows in proportion to the excess.
- **Collision avoidance.** Applied to the desired velocity after the order. Against every ship in the system (the Channel 0 data, which includes cloaked ships) and every body, it limits the closing speed to what the positional thrusters can still stop before the collision bound; when the ship is already closing too fast for that, the gap demands a hard stop and the ship flips and burns (the sum of radii plus 0.2 km). Speed along the side is kept, so the ship slides around an obstacle that is not dead ahead, and stops in front of one that is.
- **Concurrency.** One lock guards simulation state. Commands and the tick loop take it briefly. Database reads and writes happen outside it.
- **H-Space transit (INC-008).** A warp is an order like any other. While it aligns, the ship flies in C-Space as usual. In transit, the tick moves it along the line by the in-frame kinematics (clear-sky compression 1.25 × 10⁷, the hull's acceleration and top speed, starting from its entry speed), skipping collision avoidance and thrust; its velocity is its actual speed inside the frame. Its progress is saved with the order, so a freeze mid-transit resumes it. The cool-EX charges are kept as the simulated time each is ready, and are saved as time left, because simulated time restarts when a system loads. The compression is one server constant for now; H-Space terrain will make it vary along the route.

**Alternatives.**
- **A variable time step.** Rejected: results would depend on server load.
- **Per-tick database writes.** Rejected: too much write traffic for nothing a player can see.
- **Full rigid-body physics.** Rejected: static hull values are the decided model.

**Consequences.**
- `WHERE`, `LIST` and `SCAN` read live positions from the simulation when a system is active.
- A ship's last second of motion may be lost if the server crashes.
- If the server falls behind, ticks are skipped, not run faster: simulated time runs slow rather than jumping.
- A ship added to the database while its system is active is reported but not simulated until the system next activates. Nothing does that outside tests yet.
- One lock and one loop limit how far this scales. That is enough for home systems, but campaign systems will need a partitioning scheme, such as one loop per command node.

**Owner.** Idgarad Lyracant (project lead). **Status.** Decided under the INC-005 authorization, 2026-12-09.

## ADR 005 · Pushed feeds on the game WebSocket

**Context.** The views need live data: the ship's position as it moves, and ranges updating in real time (INC-006). Until now the protocol was one command, one reply, so a client could only poll.

**Decision.**
- **One connection.** A connection subscribes with `SUBSCRIBE <feed>` and stops with `UNSUBSCRIBE <feed>`. The server then pushes that feed's messages on the same WebSocket.
- **Telling messages apart.** A push has a `feed` field and never a `cmd` field. A reply always has `cmd`.
- **Ordering.** Replies stay strictly in order. Pushes may arrive between them, but never inside a reply. One send lock per connection serialises the two.
- **Subscriptions are per connection.** That is the console model (LCI): a tablet showing Navigation does not receive what an Engineering console subscribes to.
- **Rate.** Feeds push at 5 Hz (JUDGMENT: smooth enough for a plot, at a quarter of the tick rate). Each push is a snapshot of the simulation at that moment, not a diff, so a lost or late message needs no recovery.
- **Feeds in INC-006.**
  - `NAV`: the ship's own fix and the `COURSE` fields.
  - `GRID`: Channel 1 objects and passive contacts with live geometry, labelled with the connection's own `LIST` and `SCAN` indexes. Object identities are re-read from the database every 5 s; positions come from the simulation on every push.
  - Feeds will be tied to numbered channels and to view grants when grants are built. The channel-feed enforcement point checks every subscription.

**Alternatives.**
- **A second socket for feeds.** Rejected: twice the authentication, and nothing ties the two sockets to the same console.
- **Diffs instead of snapshots.** Rejected for now: smaller, but needs sequencing and resync.

**Consequences.**
- A client must read messages continuously, not only after sending a command.
- The reference client now reads in the background and hands pushes to Lua `on_feed` handlers.

**Owner.** Idgarad Lyracant (project lead). **Status.** Decided under the INC-006 authorization, 2026-12-09. The one-connection, ordering and per-connection subscription decisions stand; the feeds themselves are superseded by ADR 006 (INC-023).

## ADR 006 · Channels: owned, typed, time-limited streams of JSON entries

**Context.** The project lead's model (2026-12-10; product.md, LCI): information starts as properties and methods of things, the ship and later every fitted device, like class instances. It is directed into channels; views subscribe to channels and compose their panels from them. Players will build their own views on the same API. ADR 005's feeds (`nav`, `grid`, `ch1`) were built before this model: three hand-written push builders with fixed rates, each with its own message shape. The grid feed even puts per-connection LIST indexes into what should be one payload for every subscriber.

**Decision.**
- **A channel is a stream of JSON entries.** Every channel has:
  - **A name, and stock aliases:** `ch1` and Channel 1; later `MOUNT_01` and `m01_50mmHRG`.
  - **An owner:** the server, a ship, a device, a fleet or a player. The owner decides who it is shared with, through view grants.
  - **A source:** a method called at a rate (the nav channel is COURSE five times a second), or events as they happen (a hit, a miss, an order taking effect).
  - **A time to live for its entries.** An entry is kept in memory, for late subscribers and the "while you were gone" backlog, only until its TTL runs out. Once a missile has exploded, its entries expire and nothing keeps its history in memory.
- **The archive is separate from memory.** Channel entries are logged to an archive as they are published, so events can be reconstructed later. TTL governs memory only, never the archive.
- **Stock server-side channels.** Some channels are server-only and never subscribed or granted. They hold the truth the simulation works from, for example every ship's position in a system. Channel 0, which feeds collision avoidance, is the first. Player-visible channels are derived from them through sensing, so a ship only ever learns what it could know.
- **Every entry has the same envelope:** `channel`, `owner`, `seq` (per channel), `utc`, `ttlS`, `type` (the kind of entry, which names its definition), `source` (the object it is about or from), then `data`. Every subscriber gets exactly the same entry. Per-connection presentation such as LIST indexes belongs to the client, never to the channel.
- **Entries are read tolerantly.** A reader takes the fields it knows and ignores the rest, and a missing field reads as not available. Entry types are published specifications with versions, and an entry can be inspected for its definition: units, static or variable, baseline, display helpers.
- **Clients may cache.** A client may keep any entries it has received, for as long and in whatever form it likes (the lead, 2026-12-10). The server's TTL bounds only what the server holds.
- **Finding channels.** `CHANNELS` lists the channels a console may see: name, aliases, owner, type, rate and TTL. Subscribing names a channel or an alias.
- **Enforcement stays where ADR 005 and the information model put it.** The channel-feed enforcement point checks every subscription and delivery against the console's view.

**Alternatives.**
- **Keep bespoke feeds and add more.** Rejected: every new device would need server code to present it, and players could not find out what exists.
- **Keep history only in the archive.** Rejected: late subscribers and backlogs would need archive reads on the hot path.

**Consequences.**
- ADR 005's `feed` messages and `SUBSCRIBE <feed>` become channel entries and `SUBSCRIBE <channel>`.
- The client's `on_feed` becomes per-channel handling, and a panel can name several source channels, merged in time order.
- The archive needs a storage and volume decision. A 20 Hz simulation across many ships cannot log every tick of every channel, so the archive needs a sampling rule for each channel type.

**Approach (INC-023, JUDGMENT).**
- **Storage.** A PostgreSQL table, `channel_archive` (schema 8): channel, owner, seq, utc, type, source and the `data` as `jsonb`, indexed by owner, channel and time. A background writer inserts what is waiting once a second, and once more when the server stops; a failed write is logged and never stops the channels.
- **Sampling.** Each channel spec has an archive interval: an entry is archived if that long has passed since the last one archived on that instance (`nav` and `positions` every second, `grid` every 5 s, `ch1` every 10 s). An interval of zero archives every entry, which event channels will use.
- **Stock channels built.** `nav`, `grid` and `ch1` for each ship, and the server-only `positions` (Channel 0, aliases `0` and `channel0`) for each running system, published once a second whether or not anyone subscribes. A pump runs each subscribed channel's source method at its rate, so a channel nobody reads costs nothing except where the archive needs it.
- **Known gap.** `grid` and `ch1` lost their LIST indexes, which were per connection. Pilots name objects by name or id, or use the LIST window.

**Owner.** Idgarad Lyracant (project lead). **Status.** Decided by the project lead, 2026-12-10, including the archive ("Yes, including the archive"); built in INC-023. Retention of the archive is not yet decided.

## Home systems (decided in intent, design proposed)

The decided behaviour is in product.md. Proposed (JUDGMENT): model the home system as a campaign of kind `home`, one per account, holding systems created from a fixed template instead of an imported territory. Season campaigns and the home campaign then share the same simulation, commands and test sites. Every gameplay feature must have a fixture in the home template, which makes the template the shared test environment.

Decided: a home system is simulated only while in use and is idle otherwise. It holds generic officers only, and its starting template includes two star gates linked to each other. The MVP uses home systems only, so importing territories (ADR 001) is not needed for the MVP.

## Client boundary and information model (decided in intent)

- The server is authoritative and holds all logic. A human-readable command parser runs on the server. Responses are structured data with no presentation; clients choose how to present it.
- Information sources are kept separate in the model. Proposed (JUDGMENT): every fact a ship holds is tagged with its source.
  - **Own fix:** always exact.
  - **Channel 1, Stellar Cartography:** static infrastructure, plus live transponders.
  - **Scan results:** passive or active, with uncertainty.
  - **Channel 0, Collision Detection:** server-internal. It feeds only the Collision Avoidance System and is never sent to any client.

## Consoles, views and delegation (decided in intent, design proposed)

The decided behaviour is in product.md under LCI, delegation and doctrine. Proposed (JUDGMENT):

- **Session model.** An account is the principal and each device is authenticated separately. A connection is a console attached to a player session. A command's reply goes only to the console that sent it. Events go to every console subscribed to the channel they occur on.
- **Protocol changes.** The server pushes feed messages that no command asked for (ADR 005). Command IDs are not needed yet, because replies stay strictly in order on each connection. They return when one connection can have several commands in flight, for example doctrine scripts.
- **Enforcement points (decided).** Authorisation is checked in exactly two places on the server: the **command interpreter**, which checks every command, whether from a console or a doctrine script, against the issuer's grants on the target ship; and the **channel feeds**, which check every subscription and delivery against the console's view. Clients and layout scripts are never trusted.
- **Layouts are stored on the server (decided).** A view therefore bundles its layout, its channels and its permitted functions, and is granted as a unit. Layouts can be shared and collected into themes. Layout scripts run in the client and only present data, so they never pass an enforcement point.
- **View as the unit of grant.** A view is a server-side object that holds a set of channels and permitted functions. A grant is (view, principal, expiry), and the owner can revoke it. The server checks every command against the issuer's grants on the **target ship**, never against the connection alone. A delegate acts on several ships, so commands must name or imply a target ship.
- **Channel 0 can never be granted** or subscribed.
- **Audit.** Every order records the principal and the view that issued it, which disputes, fleets and mutiny will need.
- **Shared indexes.** Object indexes from LIST should be shared by every console in a session, so a number called out on one view means the same object on another. Today INC-001 keeps them per connection.
- **Doctrine scripts (decided in intent).** A doctrine script is a sequence of ordinary game commands with Bash-like control flow (IF/THEN/ELSE, CASE/SWITCH). Proposed (JUDGMENT): GalMud has its own small interpreter for this language instead of embedding a general-purpose engine. The language can only issue game commands, so there is no file, OS or network access to remove. Each command a script issues passes through the command interpreter's normal authorisation check. Two risks remain:
  - **Runaway scripts.** Bound steps per tick, total run time and command rate, so that a loop or a flood cannot starve a command node.
  - **Information leaks.** A condition must only read what the script's issuer could see through its grants and views. **ASSERT (decided in intent)** handles this. Every value a script reads is declared up front with its channel, field and type. The interpreter checks the declarations against the issuer's channel access when the script starts. At run time, each value is fed only by the channel-feed enforcement point. Spoofed or hacked channel data flows into scripts like any other channel data, which is intended.

  The interpreter still needs a security review before any player script executes.

## Order pipeline and simulation (decided in intent, implemented in INC-005)

The decided behaviour is in product.md under Piloting. Proposed (JUDGMENT): every order passes the same stages, in this order, whether it comes from a console or a doctrine script.

1. **Parse.** The command is understood, or it is rejected as invalid.
2. **Grants.** Is the issuer allowed to give this order to this ship? This is the command-interpreter enforcement point.
3. **XO legality check.** Is the order legal under the server's rules (for example PvP location rules)? If not, the XO refuses it. Unlike collision avoidance, the XO may say why, because the rules are public.
4. **Alert gate.** At green alert, the order is held as pending until a confirming command authorises it. At yellow or red alert, it proceeds at once.
5. **Delegation.** The XO hands the order to the responsible officer, for example the helm.
6. **Plan.** Navigation and collision planning turn the order into a course, or report it as not a valid destination.
7. **Execution.** The simulation flies the course within the hull's stored limits. Exceeding them is allowed but damages the hull.
8. **Safety.** Collision avoidance may override execution at any time.

**Simulation.** It runs at a fixed 20 ticks per second (50 ms), in memory, for each system that is active, and saves its state periodically, not every tick. A home system is active only while its player is present. Hull performance values are read from hull data, not computed. Decided in ADR 004.

**As built in INC-005** (`Server/GalMud.Server/Simulation/`): `OrderPipeline` runs stages 2 to 4 and 6 under the simulation lock. Grants allow the owner only. XO rules are `IOrderRule` services, with none registered for home systems. Stage 5, delegation, does nothing yet, because there are no officers. A confirmed order is checked by the XO and planned again against the system as it is then. `NavEngine` plans, executes and applies collision avoidance.

## Sensing (decided in intent, design not started)

- Objects carry 3D geometry. Full meshes are the target, and simpler stand-ins may come first. The server computes LIDAR returns and camera images against that geometry, from the drone's actual position.
- **The server renders camera images.** That is a significant compute requirement that will affect the server stack choice: a rasteriser or ray tracer that simulates exposure, lighting from the star and radiation noise.
- **Camera images come from a cache (decided).** Each object type is pre-rendered from **14 views, laid out like a die**. There are 6 face-on profiles (front, back, port, starboard, top, bottom) and 8 corner views between them. The worst gap between a real viewing direction and the nearest cached view is about 36°. Adding the 12 edge views (26 in total) would cut that to about 28° if 14 proves too coarse. Both figures come from a numerical check over 200,000 random directions.
- When an image is sent, the server picks the nearest view and adds that ship's own details: registry and name (for example `HMS Calriet 42-55532-1C`), decals and flags.
- **Lighting is applied at send time (decided).** Colour and surface-orientation layers are cached for each view, and the shot is relit for the actual direction of the star. Distance and scale, radiation noise and exposure are also applied per shot. Damage comes later.
- A contact's fidelity rises with the quality of sensing, from presence and range to type, ID and condition. Proposed (JUDGMENT): the server keeps each contact's fidelity per observing ship and releases only the fields that level allows.

## Simulation model (decided in intent, design not started)

- **The server is authoritative and runs continuously.** Ships keep being simulated whether or not their Warden is connected. Clients send orders and receive reports.
- **Orders are time-stamped events** that officers acknowledge. Latency is part of the fiction (see product.md).
- **Slowdown is limited to a command node** (exact size undecided) so that a busy area slows down without affecting the whole server.
