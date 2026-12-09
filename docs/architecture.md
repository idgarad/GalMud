# GalMud: Architecture

Status: design record. Nothing described here has been built yet. The decisions below were approved by the project lead in conversation on 2026-12-08. The "Approach" subsections are proposals (JUDGMENT) and are not yet confirmed.

Intent and premise: [product.md](product.md).

## ADR 001 · PostgreSQL backend, territories imported from GalaxyGen11

**Context.** GalaxyGen11 writes one SQLite file per territory. Each file is immutable, identified by `territory.id` (the lowercase SHA-256 of the seed), and records `PRAGMA application_id = 1194406193`, `user_version = 1` and model `CHJ-1`. GalaxyGen11 leaves loading the data into the game to the game itself, and gives `(territory.id, local ID)` as the portable identity. Source: GalaxyGen11 `docs/dataDictionary.md` and `docs/architecture.md` (ADR 001).

**Decision.** The server uses standard PostgreSQL. Each territory is imported into GalMud's own database. The game does not read the SQLite files at runtime.

**Alternatives considered.** Reading SQLite snapshots directly (rejected by the project lead). Other database products may be tested later.

**Consequences.** GalMud owns an import step and a Postgres schema for territory data. Campaign state lives in Postgres alongside the imported map.

**Owner.** UNASSIGNED - REQUIRES OWNER DESIGNATION. **Status.** Decided; not implemented.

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

**Owner.** UNASSIGNED - REQUIRES OWNER DESIGNATION. **Status.** Approved by the project lead on 2026-12-08.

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
