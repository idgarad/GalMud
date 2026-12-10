# GalMud: Product Intent

Status: intent record. Listing a capability here does not authorize building it. Authorized work is recorded separately.
Recorded: 2026-12-08, from a design conversation with the project lead. Every item under "Decided" is the project lead's direction. Items under "Open" are still undecided.

## Premise

GalMud is a text-based, multiplayer space game (a MUD) in the spirit of EVE Online. It runs in "NASA mode": sensors, ship systems and crews are modeled realistically, and play happens through commands and doctrine rather than real-time graphics. It should feel like commanding a submarine.

The governing rule is **"There are no windows in space"** (Leviathan Lore CX-018). Everything a crew knows about the outside comes from sensors. To see something, you deploy a sensor or camera drone. Contacts are uncertain, out of date and open to spoofing. The game reports what the ship believes, not the ground truth.

The setting is the **Leviathan** universe. The lore explains the mechanics. Where the two disagree in a small way, the mechanics win and the lore is adjusted later.

## Sources

| Source | Role |
|---|---|
| Leviathan Lore (separate repository) | Setting and the in-fiction reasons for mechanics. Key volumes: CX-000 (math holds), CX-005 (Wardens), CX-006 / CX-012 / CX-020 (campaigns), CX-013 (FTL), CX-016 (thermal), CX-017 (navigation), CX-018 (sensors), CX-019 (contracts), AX-003 (territory hierarchy). |
| GalaxyGen11 (separate repository) | Generates territories. Each one is a single SQLite snapshot built from a seed. See [architecture.md](architecture.md). |

## Decided

### Territories, campaigns and characters

- A **Territory** is a generated region of space: regions, survey sectors, systems, gates and the FTL terrain. GalaxyGen11 produces it.
- A **Campaign** is one season of play and takes place in exactly one territory. In the lore, campaign, league and season are the same cycle (CX-020).
- When a player creates an account, they create a **character** for an active campaign.

### Home system (player housing)

- Each **account** owns a **home system**: a private system outside every territory. It acts as a **permanent campaign** for that player, and the player can always connect to it.
- **Starting layout:** 1 star, 1 terran planet with 1 moon, 1 space station orbiting the moon, and **2 star gates linked to each other** within the system. The paired gates make it possible to test gate travel without a second system.
- **Simulation is limited.** A home system is idle when not in use. Only **generic officers** are present.
- **Where in the universe:** home systems exist somewhere in the universe, location unknown and deliberately unspecified.
- **First play happens here.** A new player starts in the home system with a **tutorial ship that can do everything, badly**. They learn the commands and the client there.
- **Graduation:** successfully reaching and using a star gate **unlocks joining a campaign**. The gates do not leave the system. Using one is the unlock.
- **A baseline income.** The home system pays a small baseline income. The player raises it over time by upgrading the system, which includes contracting to have planets constructed. Special seasonal rewards and challenges add features to it.
- **Safe but complete.** The home system contains **non-lethal** combat training areas. **Every gameplay feature has a test site in the home system.** For example, if gas harvesting is added, gas harvesting sites appear here too.
- The home system is also the **development test environment**.

### The player is a Warden

- The player is a **Warden**: a contracted commander (CX-005). The Warden stays physically in the Throne Worlds and commands a ship in the campaign territory remotely. This is why the player survives the loss of a ship.
- Contracts that must be signed in person are signed in the Throne Worlds, where the Warden is.

### Officers and crew

- Only **officers** are simulated as individuals. Each officer's **subordinates** are a headcount pool that acts as that officer's hit points. Individual crew members are not simulated.
- As a department loses subordinates, its station's effectiveness **falls by percentage**.
- **Officer death is permanent**, but rare. A subordinate is promoted to fill the post, at lower skill.
- Command passes to the **next senior officer**. A small ship may have a single officer covering every role.
- Crew can be replaced **only while docked at a station**. Crew losses raise **hiring and insurance costs**.
- Crew are not disposable. Everyone remains under Imperial authority and in the USO (the spacers' union), even when serving Houses at war. The crew can **refuse orders or mutiny**, including while the Warden is online.

### Ships are always present

- Unlike EVE, **ships stay in the world at all times**. Logging off does not remove a ship.
- When the Warden is offline, the **XO is acting captain**. What the XO does depends on several factors: active missions (for example, finishing a 2-hour moon-survey orbit), the next mission objective, standing orders, **idle orders** and the ship's condition.
- **Idle orders** are a standing task list for quiet periods: planetary surveys, helping with satellite maintenance, shore leave at a starbase after a few days.
- The XO can fight back, retreat, hold position or withdraw over time to the **Emperor's Mercy**, a neutral area near the territory's central star. (This term is not yet in the Leviathan Lore codex.)
- The acting captain has a **duty to protect the crew**, so the XO may **flee or surrender on their own judgment**.

### Surrender and salvage

- A surrendered ship is **taken as a prize through a salvaging corporation**, which handles the change of ownership or scrapping as a formal process.
- Because everyone is a USO member, combat aims to force a surrender, not to kill. Destroying a ship is wasteful and has consequences.

### Latency is part of the fiction

- A player's network latency is their **command link from the Throne Worlds** to the campaign. A 50 ms ping means 50 ms of command delay.
- When the server has to slow down, the explanation is that the **command node is overloaded**, so slowdown is part of the fiction.

### Server and clients

- **All game logic runs on the server.** Clients vary, and many different clients are expected.
- The server accepts **human-readable text commands** and returns **data only, as JSON**. The server never adds flavour or voice; each client presents the data according to its own theme.
- On logon, the player connects to **the last ship they connected to**, unless they choose a different ship at logon.

### Loosely Coupled Interface (LCI): consoles and views

- A player may have **several connections to their session at once**, from different devices: for example, navigation on a tablet, engineering on one monitor and tactical on a phone. Each connection is a **console**; together they act like the stations on a bridge.
- The **reference client** is the desktop client. It also serves as the user acceptance test interface. Other clients, from any author, are expected, so the JSON protocol is the contract.
- The reference client's look is customised with **Lua**: layouts, display windows, lists and macro buttons, plus handlers that interpret the JSON replies.
- **Consoles subscribe to channels.** A view's layout states which channels it uses. For example, an engineering view might subscribe only to a private ship channel and ignore Channel 1. Every console subscribed to a channel receives the same payloads; finer filtering is done by the client's Lua layouts and configuration.
- **Views (named by the project lead, 2026-12-09; formerly "screens").** A view is one bridge station's display, and the unit that is granted. The reference client shows them as tabs:
  - **Command:** a high-level overview of the ship.
  - **Navigation:** piloting, and a plot of the local area around the ship.
  - **Stellar Cartography (project lead, 2026-12-10):** territory to solar-system scale, where Navigation is local. It shows what the channels it is given carry: Channel 1's celestial objects today, and shared sensor channels (a fleet's or wing's event sites and anomalies) later. Its look follows GalaxyGen11's Stellar Cartography, and the layout presents it in 2D or 3D. INC-015 built the system scale; territory scale waits for territories.
  - **Tactical:** weapons and targeting.
  - **Engineering:** power, heat and so on.
  - **Operations:** inventories, crew counts, supplies and so on.
  - **Options:** non-diegetic client settings. It is not part of the ship, so it is never granted.
- **Views are built from channels and Lua-defined panels: an API, not bespoke screens (project lead, 2026-12-10).** "Information lives on a channel and we build views by subscribing to channels and having presentation panels that can be defined by LUA." The views a client ships with are only defaults. The work is to give layouts general panel kinds and styling, and to put the information on channels; each layout then decides what to show. For example, a Banner panel filtered from the nav channel can show the current order, or the last 3 commands with the active one in bold.
- **A panel can draw on several channels, and the layout decides what goes into it (project lead, 2026-12-10).** Channels can be narrow, for example one for missiles, one for guns and one for drones. Each can have its own view, delegated to a different person. A captain may still want one combined view, for example only HITs and MISSes from the missile and gun channels, with drones left out. So a panel names its source channels and a filter, and merges their events in time order. Events on every channel therefore need a common envelope: channel, time and type, plus their own fields.
- **Every fitted module or device gets its own channel automatically (project lead, 2026-12-10).** Each device's channel carries entries particular to that kind of device, like a document following an XML specification. A guns channel, for example, carries the turret's angle of fire, current temperature and heat generation. Each kind of device's entries are a published specification, so that any layout can find and use the fields.
- **Items are like OOP classes; channel entries describe themselves (project lead, 2026-12-10).** A channel only holds JSON entries, and any entry can be inspected for its details.
  - **Defining an item kind** (a 50 mm Heavy Rail Gun, say) defines its properties.
  - **Each property says whether it is static or derived/variable,** and can name helpers in the API that say how to show it. A variable property's definition gives its baseline: a rail gun's rate of fire is variable, and the definition states the baseline, not the current value.
  - **Items also have methods** that can be called through the API.
- **Channels are fed by the ship's methods (project lead, 2026-12-10).** The ship and its devices have methods, and their results can be directed into channels. For example, GET POSITION returns a position in a chosen frame of reference:
  - `GET POSITION TARGET1 BY SELF`: relative to the ship.
  - `GET POSITION TARGET1 BY STAR1`: in system coordinates, the base coordinates the simulation uses.
  - `GET POSITION TARGET1 BY CORE`: relative to the galactic core. This matters for fleet operations, such as gathering fleet members scattered across systems to jump to one system.

  The conversions between frames happen under the hood.
- **The reference views are generic defaults (project lead, 2026-12-10).** "I am sure players will think of some crazy self made views that are better for combat, exploration, etc." The API, meaning the channels, their specifications and the panel kinds, is the product; the default layout is one example of using it.
- **Routes are shown as the current leg for now (project lead, 2026-12-10).** Until multi-leg routes exist (the routes and autopilot candidate), the task at hand is the current order, its target and progress, and any order awaiting ENGAGE.
- **Command history lives on the server and outlasts a freeze (project lead, 2026-12-10).** "Command history should persist a freeze and that history should live server side anyway, that way someone reconnecting can see where they left off." Later, the crew will give a returning player a summary of the events that happened while they were logged off.
- **The mapping of views to bridge roles is up to the player.** A view is implied to be a bridge station, and officers can move between stations.
- **Object actions depend on the view (project lead, 2026-12-09; for when views are defined in Lua).** Objects in a view's lists get right-click actions, and which ones appear depends on the view and the kind of object. For example, a tactical view may offer LOCK and EWAR on a contact but no weapons fire, while a separate view holds the primary weapons. The menu offers only the functions the view permits. The server still checks every command against the issuer's grants, so a hidden action is a convenience, not the control.

### Views are granted, not ships (delegation)

- The model follows mainframe practice: **what is granted is a view.** A view carries its channels and the functions it may use. If a player sets up a view with channel 22 and delegates that view to someone, that person receives channel 22.
- **Full authentication.** A player authorises each device for their account. A player may also invite **another player** and grant them limited access to a specific view or set of functions on their ship. For example, someone else takes engineering while the owner handles tactical.
- **A player commands one ship, but can be a delegate on many.**
- **Fleets use delegation.** On joining a fleet, a member grants the fleet commander its FTL jump function, so the commander can synchronise jumps. From a security standpoint the fleet commander is a delegate of every ship in the fleet for FTL commands.
- **Re-delegation needs opt-in.** If a fleet commander stands down and someone else takes the role, every fleet member must actively accept the change or drop from the fleet.
- **A fleet has its own channel.** In the lore it is a mesh network: an order travels from the fleet commander in the Throne Worlds to the commander's ship, then is broadcast among the fleet's ships.
- **The XO and fleets.** When the captain is offline, the XO carries out the fleet commander's orders and may also refuse them. There are no absentee fleet members: **after 10 minutes the XO leaves the fleet.**

### Doctrine and automation

- **Automation is fully allowed.** Piloting and combat are by doctrine, so players are free to script manoeuvres such as "Evasion Pattern Epsilon".
- **Scripts are stored on the server**, because the XO is expected to run them while the player is offline. Scripts may therefore execute on the server.
- **There are two scripting systems.** Doctrine scripts run on the server and issue commands. Layout scripts define how a client presents data.
- **A doctrine script is just the player's ordinary commands with control flow added.** It is a simple Bash-like language: the normal commands (for example `LOCK TARGET 6`, `FIRE WEAPON 3`) plus constructs such as IF, THEN, ELSE, CASE and SWITCH. It is not a general-purpose programming language.
- **Doctrine scripts declare their data sources with ASSERT.** Before a script can test a value, it must declare where the value comes from and its type, the way a typed language declares `int hull`. Illustrative syntax, not final: `ASSERT HULL AS FROM CHANNEL 5 FETCH Hull AS INT`. A script then uses `IF HULL < 50 ...`.
- **When an ASSERT fails (decided 2026-12-09).** If a declared source is unavailable when the script starts, the script refuses to run and the error names the failed assert. If a source is lost mid-run (jammed, revoked, out of range), its value becomes UNKNOWN, any test on it takes the ELSE branch, and the script may declare a handler for the lost source. A script never silently reuses a stale value.
- **Layouts are also stored on the server.** Players can then share layouts and maintain themes and collections of them.
- **Authorisation is enforced on the server**, at the command interpreter (which commands an issuer may give to which ship) and at the channel feeds (which channels a console may receive). Clients enforce nothing.

### What a ship knows: channels

- **Channel 0, Collision Detection.** A secure, private broadcast from every ship. Only the Collision Avoidance System can read it; no crew can, not even the ship's own. (Matches CX-017.)
- **Channel 1, Stellar Cartography.** An open broadcast. Imperial infrastructure (stars, planets, moons, stations, gates) is static, persistent and always known. Ship transponders also broadcast here unless the ship switches its transponder off.
- **A ship's own position is always known exactly.** Every star has an orbiting command node and every planet has telemetry providers, so in any system a ship can get an accurate fix on itself.
- **Anything not on Channel 1 must come from a passive or active scan.**

### MVP definition (decided 2026-12-09)

- **The MVP is successful when a user can be created, connect to their ship, and scan and find the derelict ship nearby.** The MVP uses home systems only; territories and campaigns come later.

### First MVP feature: "Where am I?"

- A command that reports the ship's own position: the system, its absolute position, and the known objects nearby from Channel 1. It returns data only.

### Tutorial opening

- A new player's ship spawns at an **event**: a **broken-down tutorial ship** (a derelict) nearby.
- The derelict's **distress beacon is on Channel 1**, so it appears in the list of known objects. Its **transponder is broken**, so its ship type is unknown.
- **Tutorial sequence:**
  1. List the known objects. The derelict appears as an unidentified distress beacon.
  2. Order the ship to **orbit the derelict at 12 km and 10 m/s**.
  3. Report the **passive scan data**.
  4. Run a **directional scan** of the derelict.
  5. Run a **LIDAR scan** while orbiting, until the hull can be **identified**. The game reports the **expected LIDAR scan time** for the current orbit and tells the player to **raise the speed to 100 m/s** to finish faster.
- The LIDAR in this step is the **ship's own array**. LIDAR and camera drones are taught in a later tutorial.
- A **directional scan** is an active sweep limited to a **cone** in a chosen direction. Under CX-018, an active sweep can itself be detected.
- **Identifying a hull:** each hull type has a **complexity value** that sets how much LIDAR coverage is needed to identify it. Smaller and simpler hulls need less. The tutorial ship needs **10%** coverage.
- **Orbits are powered**, not gravitational, and are **coverage orbits**: the path varies at random instead of repeating one circle, so the sensors see every side of the target.

### LIST

- `LIST` always lists **one channel**. With no channel given it uses **Channel 1**, the only public channel. `LIST` and `LIST CHANNEL 1` are equivalent.
- Channel 1 includes **planets, moons, the star, stations, gates and other fixed major objects**, as well as transponders and beacons.
- Players will be able to **set up their own filtered channels with their own numbers**. This matters most for wings and fleets.
- **A ship's own sensor results go to a private channel**, which `LIST` can read.
- **Sensor data can be pooled through channels.** For example, a whole coalition could share a sensor network of satellites.
- **Channels can be attacked:** hacking, spoofing and other electronic warfare. This follows CX-018: the sensor feed is the main thing electronic warfare attacks, and a compromised feed looks exactly like reality.

### Referring to objects

- Known objects get a short **index** for reference, and can also be named **by name** when one is known, for example from a transponder. `TARGET 1` and `TARGET 'The Dragon'` both work. If a name is ambiguous, the server asks the player to clarify.
- Names will matter more once voice commands exist.

### Sensing: LIDAR, camera and fidelity

- **A ship running dark is effectively invisible.** Two ships can be 1 km apart without either knowing. Finding a ship is tense, slow work.
- **LIDAR drones** are sent to scan a direction and gradually build up the target's shape. The server sends only what the ship could itself discern. **The client reconstructs and presents it.**
- **Every object will eventually have a full 3D mesh.** Once LIDAR has covered enough of a hull to identify it, the ship can match it against hull specs in its own computer systems. The client could then, for example, overlay the matching wireframe.
- **Camera drones** return an **actual image with true perspective**, with all the real problems of photographing in space, including radiation artefacts. The client presents it.
- **LIDAR can be detected.** It is an active emission, so the target can tell it is being scanned.
- **What a contact reveals depends on fidelity.**
  - A passive scan might show that a ship is present 12 km away, but not what kind it is.
  - An active scan might give the type of ship, its ID, the hull's condition and more.
  - What you know grows with the quality of your sensing.
- **Sensor ranges (working assumption, 2026-12-09).** A passive scan reaches **100 km at best**, as the combined result of several sensors. A directional scan reaches up to **1,000 km** in a focused cone.

### Piloting (decided in part, 2026-12-09)

Grounded in CX-017 (Navigation) and CX-013 (Conventional Space).

- **Navigation is by order, not by hand.** A destination is given as relative bearing, pitch and range (`B160 P40 R220`), an object reference (`target 6, R30`) or grid coordinates. The autopilot plots and flies the course, using patterns: Alpha (straight with a zig-zag), Beta (arc) and Gamma (spiral, high sideways speed).
- **The helm tunes the plan's settings** (speed, turn rate, spiral radius) rather than steering. Manual thruster commands are delayed by several seconds while a safe firing sequence is computed.
- **Collision detection plans, collision avoidance overrides.** A blocked path or destination is reported only as not valid, never why. Ramming is impossible.
- **Collision avoidance is autonomous and runs on Channel 0.** Every ship broadcasts its collision bounds on Channel 0, **cloaked ships included**, and only the collision systems read it. A Warden can never ram anything on purpose.
- **Its reactions are visible; their cause is not.** A ship may slow, stop or swerve in apparently empty space. The collision detection system raises a warning, but never says what it is avoiding. Finding out why is the player's job, with sensors. This leak is deliberate: it is how a hidden ship can be noticed.
- **It also steers around known hazards:** marked debris fields and logged debris trajectories ("space potholes", CX-017 Land Management).
- **Ship performance is static per hull.** Top speed, acceleration and turn rate come from the ship's engineering (the lore's exotic-matter drag, thrust and mass), but they are **computed once when a hull is defined and stored with the hull data**. The simulation reads them; it does not compute drag or thrust at run time.
- **Braking: positional thrusters, or flip and burn** (project lead, 2026-12-09).
  - The navigation computer and collision avoidance slow a ship to a stop.
  - The hull data holds the positional thrusters' power, likely about 1/10 of the main drive's standard thrust (ASSUMPTION for the tutorial hull: 0.5 m/s²).
  - The thrusters brake planned stops without turning the ship.
  - Flip and burn is for emergencies only (project lead, 2026-12-09): when collision avoidance acts and the thrusters cannot stop in time, the ship turns and burns its main drive against its motion. The player can call for one with EMERGENCY STOP, which takes effect at once at any alert. Every other order, ALL STOP included, brakes on the thrusters, however long that takes; a planned order never flips by choice to arrive sooner.
  - **Starting a flip and burn immediately puts the ship at yellow alert.** It drops back when the flip and burn is completed (project lead, 2026-12-10).
  - **An automated alert ends when its operation ends (project lead, 2026-12-10).** "In general an automated alert status ends when that operation or circumstance ends." The ship goes back to the alert it had before, unless the pilot set the alert in the meantime.
- **Hull specs can be exceeded, at a cost.** A ship may be pushed past its stored limits, but doing so causes general hull damage.
- **The server simulates at a fixed 20 ticks per second.**
- **No forced jumps inside a system.** A ship may travel, or simply drift, any distance in normal space. Travel **between** systems requires a jump, through H-Space or J-Space.
- **H-Space transit inside a system: WARPTO** (project lead, 2026-12-09). The aim is parity with EVE Online in what a pilot can do with a ship's movement, using this setting's physics. The physics follows the GalaxyGen11 model (docs/calibration.md, exotic-matter.md, coupling-system.md), which supersedes the older CX-013 numbers:
  - Space is compressed in H-Space (clear-sky compression about 1.25 × 10⁷). Inside it the ship moves at its actual speed, within its sublight top speed, so the time taken comes from the ship's own speed and acceleration.
  - **Before the jump the ship aligns, gains speed and spins up.** It turns toward the destination and accelerates along the line while the EX heats to operating temperature (the spin-up). It may enter H-Space at any speed, even 0, and keeps accelerating inside; entering at speed shortens the transit.
  - **No time scale in-system.** Transit times are real seconds from that kinematics. The 1 game-hour = 1 real-minute scale is kept for interstellar J-Space later.
  - **Star gate jumps** (later) need no entry speed: for transit time, a gated ship counts as at full acceleration at once.
  - **Repeat jumps are limited by EX cooling.** In the GalaxyGen11 model the EX heats while it holds the field, and boiling limits a jump's length. For gameplay, a hull carries cool-EX charges, 3 for now, each with its own cooldown.
  - **A warp ends at the object's safe standoff,** or at a stated range from it, and is refused under 150 km (fly there instead).
- **H-Space and J-Space pass through C-Space objects (project lead, 2026-12-10).** "Objects can pass through C-Space objects without issues when in H and J Space." A warp or jump line may cross a planet, star or ship; only the drop-out point must be clear.
- **A jump can start from a standstill (project lead, 2026-12-10).** "We can jump from a standstill we just have to add transit time to the jump to account for the acceleration while in H-Space." While aligning, the nav computer never builds speed toward a body it could not stop short of (its safe radius plus the drop-out margin); with a body close ahead, the ship turns, spins up and jumps from rest, and the transit takes longer.
- **Documented errors no command can produce yet are kept (project lead, 2026-12-10).** "Keep just in case." `invalid_destination` stays on the ORBIT, APPROACH and KEEP RANGE pages for future causes.
- **Warps drop out clear of the safe space (project lead, 2026-12-10).** "Lore wise we should be backing off the safe space." Every warp drops out short of where it was aimed by 10 times the ship's diameter (a 20 m ship: 200 m), then is scattered at random by up to one diameter. A ship making consecutive jumps can then align without drifting into an object's safe space.
- **Ranges are measured beyond an object's safe radius** (project lead, 2026-12-09). The safe radius is the object's radius plus the ship's size plus the collision-avoidance margin. Every range a pilot gives is clear of the object, down to metres (`KEEP RANGE 8m`), and the nav computer says it added the safe radius. Distances may be given in m, km or AU.
- **Alert status gates orders.** Unless the ship is at yellow or red alert, an order must be authorised with a confirming command (accept, engage or confirm) before it is carried out. At yellow or red alert, orders take effect at once.
- **A home system freezes when its player is not present.**
- **Every order from the Warden goes through the XO**, who delegates it to the other officers and crew. In the lore the XO is a check on the Warden: the XO and crew are not obliged to follow an illegal order. **This is the diegetic enforcement of server rules**, such as PvP only in permitted locations.

### Database

- The server's database is **PostgreSQL**, standard with no extensions for now. Other database products may be tested later.
- The game **imports** territories into its own database. See [architecture.md](architecture.md).

### Scope approach

- Economy and markets, sovereignty and governorships, policing and piracy, repeatable exploration content and detailed season rules will be **added in stages**. The lore's own gap analysis lists these as undefined.

## Expected direction (not yet decided in detail)

From the lore. These shape the design but need game rules:

- Campaigns open when the Imperial Survey Corps installs starter gates with limited capacity. NPC Houses bid for starting systems. Players contract with Houses. Governorships pay a share of tax. A campaign closes when the Imperial Eye gate is completed (CX-006, CX-013, CX-020).
- At campaign close, holdings are liquidated with phased release, or a player can press a claim, which lasts one more campaign only (CX-012).
- A House-provided starter ship carries a 50% tax levy and assigned officers. A ship the Warden owns carries a 5% levy and officers the Warden chooses (CX-005).
- Spendable House standing, free-agent contracting between Houses, and pressure from the House when a player grows too powerful (CX-020).
- Navigation is by order, not by hand. Collision detection and avoidance block paths without saying why, and ramming is impossible (CX-017).
- Detection comes from an active sweep or from passive proximity. Running silent combined with a distortion module acts as a cloak. Identification requires cross-checking the transponder, the painted registry and the embossed registry (CX-018).
- Missions and contracts are the same object, and that includes tasks raised by the crew (CX-019).
- Thermal batteries are the ship's real hit points (CX-016).

## Open questions

- Server language and stack. Deferred until the MUD's design has been described in full.
- What drives an officer's judgment, morale and loyalty, and what triggers mutiny.
- How the Emperor's Mercy is defined: an area around the central star, and what makes it neutral.
- The size of command nodes for slowdown (per system or per sector) and how the client shows link latency.
- Doctrine scripts: whether values carry their age; whether scripts have loops and waits; and their limits on run time and command rate.
