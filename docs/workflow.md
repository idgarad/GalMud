# Workflow binding

| Concern | Where |
|---|---|
| Work authority | [work.md](work.md). The project lead authorizes increments. |
| Intent and design | [product.md](product.md) (intent), [architecture.md](architecture.md) (design and ADRs) |
| Deliverables | `Server/` (game server). `Client/` is reserved and not yet used. |
| Checks | `dotnet test Server/GalMud.sln --logger "trx;LogFilePrefix=galmud" --results-directory Reports` (needs Docker running). Results go to `Reports/` (git-ignored). |
| Accountability | Owner: Idgarad Lyracant, the project lead (designated by themselves on 2026-12-09) |
| Evidence | Test results in `Reports/`. Chat archives in `.ai/archive/`. Each increment's result is recorded in work.md. |
| Agents | Handoff: `.ai/common/handoff.md` |
