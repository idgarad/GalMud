# Handoff

Updated: 2026-12-09 (claude)

## State
- INC-001 (logon, WHERE, LIST) and INC-002 (passive SCAN) are ACCEPTED (2026-12-09) on a passing user acceptance test as TESTUSER1. Evidence: [docs/work.md](../../docs/work.md).
- The MVP definition (product.md) is met on the server side. The acceptance test used a temporary raw console, because the reference client does not exist yet.
- Branch `increment-1` (not pushed). Stack: .NET 8 + PostgreSQL (ADR 002). Server: `Server/GalMud.Server`. Tests: `dotnet test Server/GalMud.sln` (needs Docker).
- Owner: Idgarad Lyracant, the project lead (designated 2026-12-09).

## Next
- Proposed, not authorized: INC-003, a minimal desktop reference client (connect, register, logon, raw command and JSON panel, a few Lua-defined windows and macro buttons) used to run the MVP acceptance. Choose and record the UI framework and the Lua engine first, after checking their current maintenance.
- After the MVP: the console model (several devices per session, channel subscription, pushed messages, command IDs), screens and grants, doctrine scripting. Design is in docs/product.md and docs/architecture.md.

## Archive
- .ai/archive/claude/20261208T193608-design-intake.jsonl.gz and 20261208T215704-inc001.jsonl.gz (email redacted). 20261209T114404-lci-inc002.jsonl.gz covers the LCI design and INC-002 (email redacted; the full transcript, so it overlaps the earlier archives).
