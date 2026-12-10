# GalMud reference client

The desktop client and the user acceptance test interface. Design: [ADR 003](../docs/architecture.md). Scope: [docs/work.md](../docs/work.md) (INC-003). Server protocol: [Server/README.md](../Server/README.md).

| Project | What it is |
|---|---|
| `GalMud.Client.Core` | Connection, raw log, Lua layout host, window model. No UI. Every surface below uses it. |
| `GalMud.Client` | The desktop app (Avalonia). |
| `GalMud.Client.Cli` | `galmud-cli`: runs commands through the core and prints the raw log and the layout's windows. For automated checks and agents. |
| `GalMud.Client.Tests` | Tests that need no server. The end-to-end test against a real server is `Server/GalMud.Server.Tests/Inc003Tests.cs`. |
| `layouts/default.lua` | The default layout. |

## Run

Start the server first with `.\launchserver.ps1` (see Server/README.md). Then, from the repo root:

```powershell
.\launchclient.ps1                         # desktop client for the Development server
.\launchclient.ps1 -Environment Test       # ...for the Test server
.\launchclient.ps1 -Layout .\my-layout.lua
.\launchclient.ps1 -As TestUser1 -Run SCAN            # logged on as a built-in test user, then scanning
.\launchclient.ps1 -As TestUser1 -Cli WHERE, SCAN     # run commands through galmud-cli and print the results
.\launchclient.ps1 -Cli 'LOGON <name> <password>', WHERE
.\launchclient.ps1 -As TestUser1 -View navigation          # open on the Navigation view
.\launchclient.ps1 -As TestUser1 -Cli LIST -Wait 3         # also print what 3 seconds of channel entries put in the windows
.\launchclient.ps1 -As TestUser1 -Cli LIST, --pick, 'channel1:2:Warp to > 0 m'   # right-click line 2 of Channel 1, as a test
.\launchclient.ps1 -Status                 # running desktop clients
.\launchclient.ps1 -Stop                   # close every desktop client started from this repo
```

Several desktop clients can run at once, including several as the same user. By hand: `dotnet run --project Client/GalMud.Client -- [--url ws://127.0.0.1:5200/ws] [--layout path\to\layout.lua] [--run "command"]...`; each `--run` command is sent, in order, once connected.

The client connects on start. It shows one tab per view: Command, Navigation, Stellar Cartography, Tactical, Engineering and Operations hold the layout's windows and buttons, and Options holds the client's own settings (server, layout, the channels subscribed, and whether channel entries are shown in the raw log; by default they are counted, not shown). After a successful `LOGON` the client subscribes to the channels the layout asks for. Type commands in the bottom box (Enter sends, Up/Down recalls), or use the macro buttons. Right-click an object in a list (Channel 1, Contacts, Grid objects) for its menu of orders, such as Warp to > 0 m or Align to; choosing one sends its command as if typed. The Navigation view's Bookmarks list shows `BOOKMARKS` (its button lists them again), and a bookmark's menu offers Warp to, Go to, Align to and Delete. The Stellar Cartography view charts the whole system from Channel 1: the chart, after GalaxyGen11's orbital chart, centres on the star with orbit distances on a log scale, and marks your ship (cyan), your bookmarks (gold) and Channel 1 ships and beacons. Click a body with satellites (the planet) to centre on it, and click the centre to step back out. Drag to rotate the 3D view, use the wheel or +/- to zoom, Home to reset, and the 3D/2D box to switch to the plan view. Its System objects list shows each body under what it orbits, with the orbit and your range, and has the object menus. The raw log on the right shows every command sent and every reply exactly as received. If the server closes the connection, for example when it shuts down, the log says so at once ("Server closed the connection: Server shutting down.") and the client shows itself not connected. The one exception is that passwords in `REGISTER` and `LOGON` are shown as `********`, and the recall history keeps only the masked form.

Command-line runner (each argument is one command; `-` reads commands from standard input):

```powershell
dotnet run --project Client/GalMud.Client.Cli -- "LOGON <name> <password>" WHERE LIST SCAN
```

`--pick "<window>:<line>:<label> > <label>"` chooses a menu entry for a list line, as a right-click would, and sends its command, in order with the commands (so `LIST` can fill the list first). A bad pick prints the labels that were available and exits with 1. Quote it: `>` is a shell redirect.

Commands given as arguments, including passwords, are visible to other processes on the machine. Use test accounts.

## Layouts

A layout is a Lua script that declares views, windows and macro buttons and turns replies and channel entries ([ADR 006](../docs/architecture.md)) into window content. The API is documented at the top of [layouts/default.lua](layouts/default.lua): `view{id, channels}` names the channels a view needs, `window{..., view}` and `button{..., view}` place things in a view (`command` by default; the view ids are fixed), `on_channel` handles a channel's entries (the whole envelope; the channel's fields are in `entry.data`), a `log` window merges the entries of one or more `sources` channels in time order, through an optional `filter` and a `format` function, keeping the last `max` lines (INC-023; the Operations view's Ship's log is an example), `set_plot` draws a `plot` window (top-down, zoomed with the mouse wheel), and `set_chart` draws a `chart` window (INC-015: bodies with their parents and markers in star-centred km; `projection` "2d" or "3d" and `focus` are starting values the pilot can change). `set_items` lines may be tables with an object `id` and `kind`, and `menu{kind, items}` declares nested right-click menus for kinds of objects, whose commands may use `{id}` (INC-011). Lines may also have a `style`, `bold`, `dim` or `alert`, and a `banner` window shows its lines in a strip across the top of its view, above the buttons (INC-021). Lists and banners update their rows in place, so a row keeps its place under the pointer while pushes arrive.

- Layouts present data only. They cannot send commands; a macro button holds a fixed command, and a menu entry a command with the object's id filled in. Only a plain id (`kind:number`) is ever filled in, and a malformed menu stops the layout from loading.
- They run sandboxed: `os`, `io`, `package`, `require`, `load`, `loadfile`, `dofile`, `debug`, `collectgarbage` and `luanet` are removed. Each call into a layout has a 1-second budget, after which it is stopped and the error shown in the log.
- An error in a layout is shown in the log and never stops the raw log or later replies. If the layout fails to load, the client still runs with the raw log and command box.
- JSON `null` arrives as `nil`.

## Test

```powershell
dotnet test Server/GalMud.sln
```

This runs the server and client tests. Docker is needed for the server tests.
