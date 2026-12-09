# Handoff

Updated: 2026-12-09 (claude)

## State
- INC-001 (logon, WHERE, LIST) and INC-002 (passive SCAN) are ACCEPTED (2026-12-09).
- INC-004 (test users TestUser1..10, password `galmud-test`, Development and Test only; multi-client tests) is VERIFIED and awaiting acceptance.
- INC-003 (desktop reference client) is VERIFIED and awaiting acceptance. The project lead should run the acceptance test through the GUI. Evidence: [docs/work.md](../../docs/work.md).
- Branch `increment-1` (not pushed). Server: `Server/GalMud.Server`. Client: `Client/` (see Client/README.md; ADR 003: Avalonia 12.2.1 + NLua 1.7.9). Tests: `dotnet test Server/GalMud.sln` runs both suites (server tests need Docker).
- To test as an agent: `.\launchserver.ps1 -Environment Test -Background`, then `.\launchclient.ps1 -Environment Test -As TestUser1 -Cli <commands>` (several desktop clients: repeat `-As TestUser1 -Run <command>`) (prints the raw log and the layout windows). Clean up with `-Stop -Database` or `-ResetDatabase -Confirm:$false`. Leave the Development environment (`galmud-dev`) to the owner.
- Owner: Idgarad Lyracant, the project lead (designated 2026-12-09).

## Next
- No increment is authorized beyond INC-004.
- Candidates: the tutorial continuation (coverage orbit, directional scan, LIDAR); after that the console model (several devices per session, channel subscription, pushed messages, command IDs), screens and grants, and doctrine scripting. Design is in docs/product.md and docs/architecture.md.

## Archive
- .ai/archive/claude/20261208T193608-design-intake.jsonl.gz and 20261208T215704-inc001.jsonl.gz (email redacted). 20261209T114404-lci-inc002.jsonl.gz covers the LCI design and INC-002 (email redacted; the full transcript, so it overlaps the earlier archives).
- .ai/archive/claude/20261209T121146-inc003-client.jsonl.gz covers INC-003 (email redacted; full transcript, overlapping the earlier archives).
- .ai/archive/claude/20261209T132651-inc004-multiclient.jsonl.gz covers the launch scripts and INC-004 (email redacted; full transcript).
