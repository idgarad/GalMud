# Handoff

Updated: 2026-12-09 (claude, after INC-011)

## State
- INC-001 (logon, WHERE, LIST) and INC-002 (passive SCAN) are ACCEPTED (2026-12-09).
- INC-005 (simulation at 20 ticks per second, the hulls table, navigation orders through the order pipeline, collision avoidance, positional thrusters and flip and burn, COURSE polling) is ACCEPTED (2026-12-09, at 02c825a). Code: `Server/GalMud.Server/Simulation/`; design: ADR 004. To try it: `ALERT RED`, or give the order and then `ENGAGE`; for example `LIST`, `ORBIT 1 AT 10`, `ENGAGE`, `COURSE`. The system runs only while a connection is open, so keep a desktop client connected while polling with the CLI.
- INC-004 (test users TestUser1..10, password `galmud-test`, Development and Test only; multi-client tests) is ACCEPTED (2026-12-09).
- INC-003 (desktop reference client) is ACCEPTED (2026-12-09). Evidence: [docs/work.md](../../docs/work.md).
- Branch `increment-1` (not pushed). Server: `Server/GalMud.Server`. Client: `Client/` (see Client/README.md; ADR 003: Avalonia 12.2.1 + NLua 1.7.9). Tests: `dotnet test Server/GalMud.sln` runs both suites (server tests need Docker).
- To test as an agent: `.\launchserver.ps1 -Environment Test -Background`, then `.\launchclient.ps1 -Environment Test -As TestUser1 -Cli <commands>` (several desktop clients: repeat `-As TestUser1 -Run <command>`) (prints the raw log and the layout windows). Clean up with `-Stop -Database` or `-ResetDatabase -Confirm:$false`. Leave the Development environment (`galmud-dev`) to the owner.
- Owner: Idgarad Lyracant, the project lead (designated 2026-12-09).

## Next
- INC-006 (views as client tabs, pushed NAV and GRID feeds, Navigation plot) is VERIFIED and awaits the lead's acceptance. See docs/work.md and ADR 005. To try it: `.\launchclient.ps1 -Environment Test -As TestUser1 -View navigation -Run 'ALERT RED', LIST, 'ORBIT 1 AT 6'`; headless: add `-Cli ... -Wait 3`. INC-006 also fixed an INC-005 defect (an orbit approach set off CAS).
- INC-007 (flip and burn only for collision avoidance or the new `EMERGENCY STOP`; ALL STOP and every other order brake on the thrusters) is VERIFIED and awaits the lead's acceptance. It also fixed an INC-005 defect: saved APPROACH orders could not be read back.
- INC-008 (WARPTO: H-Space transit to an object; align, speed and spin-up; 3 cool-EX charges; GalaxyGen11 kinematics, no time scale in-system) is VERIFIED and awaits the lead's acceptance. It is the first step of the lead's goal of navigation parity with EVE Online; the candidate roadmap (bookmarks and ALIGN, docking, gates, routes) is at the top of docs/work.md. To try it: `-Cli 'ALERT RED', LIST, 'WARPTO <planet index>' -Wait 30`, and poll COURSE from a second session.
- INC-009 (MAN, the in-game manual: one page per command in `Server/GalMud.Server/Manual/`; `GameSession.Verbs` is the single list of command words, and T68 fails if a command has no page) is VERIFIED and awaits acceptance. When adding a command, add its word to `Verbs` and a page. INC-008 was revised before acceptance: WARPTO `AT` is now from the object's surface, with a nav-computer message (`messages` on order replies).
- INC-010 (every range is measured beyond the target's safe radius, with the nav message `safe_radius_added`; distance units `8m`, `1.5km`, `2au`; arrival judged to 1 m) is VERIFIED and awaits acceptance. It settles the earlier question about ranges from the surface, and replaces INC-008's `radius_added`. Orders keep the typed range in `NavOrder.GivenKm`, and replies give `centreKm`. In the Test environment, LIST indexes and ids are per session (run LIST first in the same `-Cli` call), and `beacon:1` is the stable id of the home beacon.
- INC-011 (right-click menus on list objects, declared in the layout's Lua with `menu{}` and `{id}`; zero distances; `ORBIT ATDISTANCE` / `AT` / `ATSPEED`) is VERIFIED and awaits acceptance. To test a menu headless: `.\launchclient.ps1 -Environment Test -As TestUser1 -Cli LIST, --pick, 'channel1:<line>:Warp to > 0 m'` (line numbers follow LIST's order; check them first). The desktop context menu has not been tried by hand.
- The lead's lore for FTL now lives in GalaxyGen11 docs (calibration.md, exotic-matter.md, coupling-system.md), which supersede the older CX-013 numbers.
- Open piloting question, with today's behaviour kept until decided: should yellow alert drop back to green after a flip and burn (today it stays)? Candidate: an Emergency stop button in the default layout.
- Other candidates: the tutorial continuation (directional scan, LIDAR); after that the console model (several devices per session, channel subscription, pushed messages, command IDs), views and grants, and doctrine scripting. Design is in docs/product.md and docs/architecture.md.

## Archive
- .ai/archive/claude/20261208T193608-design-intake.jsonl.gz and 20261208T215704-inc001.jsonl.gz (email redacted). 20261209T114404-lci-inc002.jsonl.gz covers the LCI design and INC-002 (email redacted; the full transcript, so it overlaps the earlier archives).
- .ai/archive/claude/20261209T121146-inc003-client.jsonl.gz covers INC-003 (email redacted; full transcript, overlapping the earlier archives).
- .ai/archive/claude/20261209T132651-inc004-multiclient.jsonl.gz covers the launch scripts and INC-004 (email redacted; full transcript).
- .ai/archive/claude/20261209T140717-inc005-piloting.jsonl.gz covers the piloting design and INC-005 (email redacted; full transcript up to the archive point, so the last exchanges of the session are not in it).
- .ai/archive/claude/20261209T142429-inc005-accepted.jsonl.gz covers the braking, thrusters and flip-and-burn revisions and INC-005's acceptance (email redacted; full transcript, overlapping the previous archive).
- .ai/archive/claude/20261209T145017-inc006-views.jsonl.gz covers INC-005's acceptance record, INC-003/004 acceptance and INC-006 (email redacted; full transcript up to the archive point).
- .ai/archive/claude/20261209T151542-inc007-emergency-flip.jsonl.gz covers INC-007 (email redacted; full transcript up to the archive point, overlapping the INC-006 archive).
- .ai/archive/claude/20261209T165034-inc008-warpto.jsonl.gz covers INC-008, WARPTO, and the navigation-parity roadmap (email redacted; full transcript up to the archive point, overlapping the INC-007 archive).
- .ai/archive/claude/20261209T170607-inc009-man.jsonl.gz covers INC-009 (MAN) and the WARPTO AT revision (email redacted; full transcript up to the archive point, overlapping the INC-008 archive).
- .ai/archive/claude/20261209T173806-inc010-safe-radius.jsonl.gz covers INC-010 (safe-radius ranges, distance units) (email redacted; full transcript up to the archive point, overlapping the INC-009 archive).
- .ai/archive/claude/20261209T185529-inc011-menus.jsonl.gz covers INC-011 (menus, zero distances, ORBIT ATSPEED) (email redacted; full transcript up to the archive point, overlapping the INC-010 archive).
