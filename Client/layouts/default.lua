-- GalMud default layout (reference client).
-- A layout only presents data: it fills the views with windows and macro buttons, and turns server replies
-- and channel entries (JSON, see Server/README.md and ADR 006) into window content. It cannot send commands or
-- touch files: buttons and menus hold commands that the pilot sends by choosing them. The client subscribes to the
-- channels the views declare (and the log windows draw on) once logged on. This is one example of using the API:
-- a player's own layout can use the same channels and panels differently.
--
-- API:
--   view{ id = "...", channels = { "nav", "grid" } }   -- views: command, navigation, cartography, tactical, engineering, operations
--   window{ id = "...", title = "...", kind = "text" | "list" | "plot" | "chart" | "banner", view = "..." }   -- view defaults to command
--                                               -- banner: lines in a strip across the top of its view (INC-021)
--   button{ label = "...", command = "...", view = "..." }
--   on("<cmd>", function(reply) ... end)       -- "*" receives every reply after its own handler
--   on_channel("<channel>", function(entry) ... end)   -- channel entries (ADR 006): entry.channel, owner, seq, utc,
--                                               -- ttlS, type, source, and entry.data with the channel's own fields
--   window{ id = "...", kind = "log", sources = { "nav", "grid" }, max = 200,   -- a log over one or more channels
--     filter = function(entry) return true end,  -- optional: keep this entry?
--     format = function(entry) return "line" end }  -- a line (or { text =, style = }); nil skips; merged by time
--   set_text("<window id>", "text")
--   set_items("<window id>", { "line 1", { text = "line 2", id = "beacon:1", kind = "beacon", style = "bold" } })
--                                               -- a line with an id and kind gets that kind's menus
--                                               -- style: "bold", "dim" or "alert" (INC-021); for lists and banners
--                                               -- set_text on a banner sets one line per text line
--   menu{ kind = "beacon" | { "planet", "moon" } | "*", items = {
--     { label = "...", command = "WARPTO {id} AT 0m" },        -- {id}: the object's id
--     { label = "...", items = { ... } } } }                  -- a submenu (up to 4 deep)
--   set_plot("<window id>", { range_km = 100, points = { { x = 0, y = 0, label = "", style = "self" } } })
--   set_chart("<window id>", { projection = "3d" | "2d", focus = "body:2",   -- a system chart (INC-015)
--     bodies = { { id = "body:1", kind = "star", name = "Home", parent = nil, x = 0, y = 0, z = 0 } },  -- star-centred km
--     markers = { { x = 0, y = 0, z = 0, label = "", style = "self" | "bookmark" | "ship" | "beacon" } } })
--                                               -- projection and focus are starting values; the pilot may change them
--   print(value)                                -- writes to the client log
-- JSON null arrives as nil, so a field the server sent as null is simply missing.

-- Views and their channels ---------------------------------------------------------------------------

view{ id = "command",    channels = { "nav" } }
view{ id = "navigation", channels = { "nav", "grid" } }
view{ id = "cartography", channels = { "ch1", "nav" } }
view{ id = "operations", channels = { "nav" } }
-- Tactical and Engineering have no systems reporting yet.

-- The task at hand (INC-021): a banner at the top of each of these views, filled from the nav channel below.
local TASK_VIEWS = { "command", "navigation", "cartography", "operations" }
for _, v in ipairs(TASK_VIEWS) do
  window{ id = "task_" .. v, title = "Task", kind = "banner", view = v }
end

-- Command: a high-level overview of the ship.
window{ id = "ship",     title = "Ship",      kind = "text" }
window{ id = "overview", title = "Overview",  kind = "text" }
window{ id = "status",   title = "Status",    kind = "text" }
window{ id = "channel1", title = "Channel 1", kind = "list" }
window{ id = "contacts", title = "Contacts",  kind = "list" }
window{ id = "manual",   title = "Manual",    kind = "text" }

button{ label = "Where",  command = "WHERE" }
button{ label = "List",   command = "LIST" }
button{ label = "Scan",   command = "SCAN" }
button{ label = "Course", command = "COURSE" }
button{ label = "Manual", command = "MAN" }

-- Navigation: the local grid, plotted and tabled, and the course.
window{ id = "plot",   title = "Local grid (top-down, grid axes)", kind = "plot", view = "navigation" }
window{ id = "grid",   title = "Grid objects",                     kind = "list", view = "navigation" }
window{ id = "course", title = "Course",                           kind = "text", view = "navigation" }
window{ id = "bookmarks", title = "Bookmarks",                     kind = "list", view = "navigation" }

button{ label = "Course",   command = "COURSE",   view = "navigation" }
button{ label = "Hold",     command = "HOLD",     view = "navigation" }
button{ label = "All stop", command = "ALL STOP", view = "navigation" }
button{ label = "Engage",   command = "ENGAGE",   view = "navigation" }
button{ label = "Bookmarks", command = "BOOKMARKS", view = "navigation" }

-- Stellar Cartography (INC-015): the system at solar-system scale, from Channel 1 and the ship's own fix, plus
-- the account's bookmarks. Navigation is the local grid; this is everything Channel 1 carries in the system.
window{ id = "chart",  title = "System chart (log radius)", kind = "chart", view = "cartography" }
window{ id = "system", title = "System objects",            kind = "list",  view = "cartography" }

button{ label = "Bookmarks", command = "BOOKMARKS", view = "cartography" }

-- Operations: the ship's orders, newest first, from the nav channel (INC-021). Inventories, crew and supplies come later.
window{ id = "orders", title = "Orders (newest first)", kind = "list", view = "operations" }

-- The ship's log (INC-023): an example of a log panel. It keeps a line for each nav entry where the alert or the
-- phase changed, so the 5-a-second channel becomes a short history. A log can draw on several channels at once.
local last_state = nil
window{ id = "shiplog", title = "Ship's log", kind = "log", view = "operations", sources = { "nav" }, max = 100,
  filter = function(e)
    local state = e.data.alert .. "/" .. e.data.phase
    local changed = state ~= last_state
    last_state = state
    return changed
  end,
  format = function(e)
    local text = string.format("%s  alert %-6s  %s", string.sub(e.utc, 12, 19), string.upper(e.data.alert), (e.data.phase:gsub("_", " ")))
    return { text = text, style = e.data.alert == "red" and "alert" or nil }
  end }

-- Formatting -----------------------------------------------------------------------------------------

local AU_KM = 149597870.7

local function range(km)
  if km >= 1e6 then
    return string.format("%.3f AU", km / AU_KM)
  end
  if km < 1 then
    return string.format("%.0f m", km * 1000) -- precision manoeuvres are given in metres
  end
  return string.format("%.1f km", km)
end

local function heading(o)
  return string.format("B%05.1f P%+05.1f", o.bearing, o.pitch)
end

local function describe_order(o)
  if o == nil then return "none" end
  local text = o.type
  if o.target then text = text .. " " .. o.target end
  -- Ranges as given, beyond the target's safe radius (INC-010).
  if o.radiusKm then text = text .. " at " .. range(o.radiusKm) end
  if o.rangeKm then text = text .. " range " .. range(o.rangeKm) end
  if o.atKm then text = text .. " at " .. range(o.atKm) end
  if o.destination then text = text .. " to " .. o.destination end
  if o.speedMs then text = text .. string.format(", %.0f m/s", o.speedMs) end
  if o.override then text = text .. " OVERRIDE" end
  return text
end

-- An order in plain words, for the task banner and the order log (INC-021).
local function task_phrase(o)
  local t, target = o.type, o.target or "?"
  if t == "orbit" then return "Orbit " .. target .. " at " .. range(o.radiusKm or 0) end
  if t == "approach" then return "Approach " .. target .. (o.rangeKm and (" within " .. range(o.rangeKm)) or "") end
  if t == "keep_range" then return "Keep " .. range(o.rangeKm or 0) .. " from " .. target end
  if t == "goto" then return "Go to " .. (o.destination or "a point") end
  if t == "hold" then return "Hold position" end
  if t == "stop" then return "All stop" end
  if t == "emergency_stop" then return "Emergency stop" end
  if t == "warp" then
    return "Warp to " .. target .. ((o.atKm and o.atKm > 0) and (" at " .. range(o.atKm)) or "")
  end
  if t == "align" then return "Align to " .. target end
  return t
end

local function ago(s)
  if s < 60 then return string.format("%.0f s ago", s) end
  if s < 3600 then return string.format("%.0f min ago", s / 60) end
  return string.format("%.1f h ago", s / 3600)
end

-- The banner: what the ship is doing now (bold), an order awaiting ENGAGE or collision avoidance (alert), and
-- the two orders before (dim).
local function task_lines(c)
  local lines = {}
  local now = "No orders"
  if c.order then
    now = string.format("NOW: %s  |  %s  |  %.0f m/s", task_phrase(c.order), (c.phase:gsub("_", " ")), c.speedMs)
  end
  if c.warp then
    local w = c.warp
    if w.phase == "in_transit" then
      now = now .. string.format("  |  in H-Space, drop-out in %.1f s", w.transitLeftS)
    else
      now = now .. string.format("  |  spin-up %.1f s, %s", w.spinupLeftS, w.aligned and "aligned" or "turning")
    end
  end
  lines[1] = { text = now, style = c.order and "bold" or "dim" }
  if c.pending then
    lines[#lines + 1] = { style = "alert", text = string.format("AWAITING ENGAGE: %s  (lapses in %.0f s)",
      task_phrase(c.pending.order), c.pending.expiresInS) }
  end
  if c.cas.engaged then lines[#lines + 1] = { text = "COLLISION AVOIDANCE ACTIVE", style = "alert" } end
  local before = 0
  for _, h in ipairs(c.orders or {}) do
    if not h.active and before < 2 then
      before = before + 1
      lines[#lines + 1] = { text = string.format("before: %s  (%s)", task_phrase(h.order), ago(h.agoS)), style = "dim" }
    end
  end
  return lines
end

-- Shared by the COURSE reply and the nav channel, which carry the same fields.
local function course_text(c)
  local lines = {
    string.format("Alert:   %s", string.upper(c.alert)),
    string.format("Order:   %s", describe_order(c.order)),
    string.format("Phase:   %s", c.phase),
    string.format("Speed:   %.1f m/s", c.speedMs),
    string.format("Facing:  %+.2f %+.2f %+.2f", c.facing[1], c.facing[2], c.facing[3]),
  }
  if c.pending then
    lines[#lines + 1] = string.format("Pending: %s (%s) - confirm within %.0f s", c.pending.verb, describe_order(c.pending.order), c.pending.expiresInS)
  end
  if c.warp then
    local w = c.warp
    if w.phase == "in_transit" then
      lines[#lines + 1] = string.format("Warp:    IN H-SPACE to %s, drop-out in %.1f s", w.destination, w.transitLeftS)
    else
      lines[#lines + 1] = string.format("Warp:    aligning to %s, spin-up %.1f s, %s", w.destination, w.spinupLeftS,
        w.aligned and "aligned" or "turning")
    end
  end
  if c.flipAndBurn then lines[#lines + 1] = "FLIP AND BURN" end
  if c.cas.engaged then lines[#lines + 1] = "COLLISION AVOIDANCE ACTIVE" end
  lines[#lines + 1] = string.format("CAS warnings: %d   Hull stress: %.2f", c.cas.warnings, c.hullStress)
  if c.exCharges then
    local ex = c.exCharges
    local text = string.format("EX charges: %d/%d", ex.ready, ex.total)
    if ex.nextReadyInS then text = text .. string.format(", next in %.0f s", ex.nextReadyInS) end
    lines[#lines + 1] = text
  end
  return table.concat(lines, "\n")
end

-- Menus (INC-011) --------------------------------------------------------------------------------------
-- Right-clicking a line about an object (in Channel 1, Contacts or Grid objects) opens these. {id} becomes the
-- object's id, never its LIST number, which changes as the ship moves. Ranges are beyond the safe radius.

-- One entry per distance: label, then the command with the distance filled in for %s.
local function distances(command, list)
  local items = {}
  for _, d in ipairs(list) do
    items[#items + 1] = { label = d, command = string.format(command, (d:gsub(" ", ""))) }
  end
  return items
end

local function with_default(default, items)
  table.insert(items, 1, { label = "Default", command = default })
  return items
end

-- Orbit at a distance: at the default speed, or at the fastest the drive can hold there (SPEED MAX).
local orbit_distances = {}
for _, d in ipairs({ "0 m", "500 m", "1 km", "5 km", "10 km", "50 km" }) do
  local cmd = "ORBIT {id} ATDISTANCE " .. (d:gsub(" ", ""))
  orbit_distances[#orbit_distances + 1] = { label = d, items = {
    { label = "Default speed", command = cmd },
    { label = "Max speed", command = cmd .. " SPEED MAX" },
  } }
end

local orbit_speeds = { { label = "Max", command = "ORBIT {id} ATSPEED MAX" } }
for _, v in ipairs({ 50, 100, 200, 300 }) do
  orbit_speeds[#orbit_speeds + 1] = { label = v .. " m/s", command = "ORBIT {id} ATSPEED " .. v }
end

-- Objects only: bookmarks have their own menu below, since ORBIT, APPROACH and KEEP RANGE refuse them.
local OBJECT_KINDS = { "star", "planet", "moon", "station", "gate", "ship", "beacon", "contact" }

menu{ kind = OBJECT_KINDS, items = {
  { label = "Orbit", items = {
    { label = "At distance", items = orbit_distances },
    { label = "At speed", items = orbit_speeds },
  } },
  { label = "Approach", items = with_default("APPROACH {id}", distances("APPROACH {id} WITHIN %s", { "0 m", "500 m", "1 km", "10 km" })) },
  { label = "Keep range", items = distances("KEEP RANGE {id} %s", { "0 m", "8 m", "100 m", "1 km", "10 km", "50 km" }) },
  { label = "Go to", items = with_default("GOTO {id}", distances("GOTO {id} R %s", { "0 m", "1 km", "10 km" })) },
  { label = "Warp to", items = with_default("WARPTO {id}", distances("WARPTO {id} AT %s", { "0 m", "10 km", "50 km", "100 km" })) },
  { label = "Align to", command = "ALIGN TO {id}" },
} }

-- Bookmarks (INC-014): a bookmark has no size, so Default is right on it and a distance is short of it.
menu{ kind = "bookmark", items = {
  { label = "Warp to", items = with_default("WARPTO {id}", distances("WARPTO {id} AT %s", { "10 km", "50 km", "100 km" })) },
  { label = "Go to", items = with_default("GOTO {id}", distances("GOTO {id} R %s", { "1 km", "10 km" })) },
  { label = "Align to", command = "ALIGN TO {id}" },
  { label = "Delete", command = "UNBOOKMARK {id}" },
} }

-- Replies --------------------------------------------------------------------------------------------

-- The account's bookmarks in this system, as last listed (INC-014).
local bookmarks = {}

-- Stellar Cartography state (INC-015): the last CH1 push and the ship's own position from NAV.
local ch1 = nil
local own_km = nil

local function distance(a, b)
  return math.sqrt((a[1] - b[1]) ^ 2 + (a[2] - b[2]) ^ 2 + (a[3] - b[3]) ^ 2)
end

-- The chart: bodies from Channel 1; the ship, bookmarks and other Channel 1 ships as markers.
local function show_chart()
  if ch1 == nil then return end
  local bodies, markers = {}, {}
  for _, o in ipairs(ch1.objects) do
    if o.kind == "ship" or o.kind == "beacon" then
      markers[#markers + 1] = { x = o.km[1], y = o.km[2], z = o.km[3], label = o.name or o.id, style = o.kind }
    else
      bodies[#bodies + 1] = { id = o.id, kind = o.kind, name = o.name, parent = o.parent,
        x = o.km[1], y = o.km[2], z = o.km[3], radius_km = o.radiusKm }
    end
  end
  for _, b in ipairs(bookmarks) do
    markers[#markers + 1] = { x = b.km[1], y = b.km[2], z = b.km[3], label = b.name, style = "bookmark" }
  end
  if own_km then
    markers[#markers + 1] = { x = own_km[1], y = own_km[2], z = own_km[3], label = "you", style = "self" }
  end
  set_chart("chart", { projection = "3d", bodies = bodies, markers = markers })
end

-- The system list: bodies indented under what they orbit, with the orbit radius and the range from the ship,
-- then Channel 1 ships and beacons. Lines carry ids, so they get the object menus.
local function show_system()
  if ch1 == nil then return end
  local by_id, children, roots, others = {}, {}, {}, {}
  for _, o in ipairs(ch1.objects) do
    if o.kind == "ship" or o.kind == "beacon" then
      others[#others + 1] = o
    else
      by_id[o.id] = o
    end
  end
  for _, o in ipairs(ch1.objects) do
    if by_id[o.id] then
      if o.parent and by_id[o.parent] then
        children[o.parent] = children[o.parent] or {}
        table.insert(children[o.parent], o)
      else
        roots[#roots + 1] = o
      end
    end
  end
  local lines = { string.format("System: %s", ch1.system.name) }
  local function add(o, depth)
    local orbit = ""
    if o.parent and by_id[o.parent] then orbit = "orbit " .. range(distance(o.km, by_id[o.parent].km)) end
    local from_ship = own_km and range(distance(o.km, own_km)) or "?"
    lines[#lines + 1] = { id = o.id, kind = o.kind, text = string.format("%-30s %-8s %-22s %14s",
      string.rep("  ", depth) .. (o.name or o.id), o.kind, orbit, from_ship) }
    for _, c in ipairs(children[o.id] or {}) do add(c, depth + 1) end
  end
  for _, o in ipairs(roots) do add(o, 0) end
  for _, o in ipairs(others) do
    lines[#lines + 1] = { id = o.id, kind = o.kind, text = string.format("%-30s %-8s %-22s %14s",
      o.name or "(unidentified)", o.kind, "", own_km and range(distance(o.km, own_km)) or "?") }
  end
  set_items("system", lines)
end

on("logon", function(r)
  if not r.ok then return end
  set_text("ship", string.format("%s  (%s hull, id %d)", r.ship.name or "(unnamed)", r.ship.hull, r.ship.id))
  set_items("channel1", {})
  set_items("contacts", {})
  bookmarks = {}
  set_items("bookmarks", {})
  ch1, own_km = nil, nil
  set_items("system", {})
end)

-- Bookmarks: BOOKMARKS fills the window; BOOKMARK and UNBOOKMARK keep it up to date until the next one.
-- Ranges are as of each reply.
local function show_bookmarks()
  local lines = {}
  for _, b in ipairs(bookmarks) do
    lines[#lines + 1] = { id = b.id, kind = "bookmark", text = string.format("%2d  %-20s %14s  %s",
      b.index, b.name, range(b.rangeKm), heading(b)) }
  end
  if #lines == 0 then lines[1] = "No bookmarks in this system. BOOKMARK <name> saves where you are." end
  set_items("bookmarks", lines)
  show_chart()
end

on("bookmarks", function(r)
  if not r.ok then return end
  bookmarks = r.bookmarks
  show_bookmarks()
end)

on("bookmark", function(r)
  if not r.ok then return end
  bookmarks[#bookmarks + 1] = r.bookmark
  show_bookmarks()
end)

on("unbookmark", function(r)
  if not r.ok then return end
  for i, b in ipairs(bookmarks) do
    if b.id == r.id then table.remove(bookmarks, i) break end
  end
  show_bookmarks()
end)

on("where", function(r)
  if not r.ok then return end
  local f = r.fix
  set_text("ship", string.format(
    "%s  (%s hull, id %d)\nSystem:   %s\nPosition: %.1f, %.1f, %.1f km (%s frame, %s fix)\nVelocity: %.3f, %.3f, %.3f km/s\nState:    %s",
    r.ship.name or "(unnamed)", r.ship.hull, r.ship.id,
    f.system.name,
    f.km[1], f.km[2], f.km[3], f.frame, f.source,
    f.velocityKmS[1], f.velocityKmS[2], f.velocityKmS[3],
    f.state))
end)

on("list", function(r)
  if not r.ok then return end
  local lines = {}
  for _, o in ipairs(r.objects) do
    lines[#lines + 1] = { id = o.id, kind = o.kind, text = string.format("%2d  %-8s %-18s %14s  %s",
      o.index, o.kind, o.name or "(unidentified)", range(o.rangeKm), heading(o)) }
  end
  set_items("channel1", lines)
end)

on("scan", function(r)
  if not r.ok then return end
  local lines = {}
  for _, c in ipairs(r.contacts) do
    lines[#lines + 1] = { id = c.id, kind = "contact", text = string.format("%2d  %-12s %14s  %s  [%s]",
      c.index, c.id, range(c.rangeKm), heading(c), c.source) }
  end
  if #lines == 0 then
    lines[1] = string.format("No contacts within %s.", range(r.maxRangeKm))
  end
  set_items("contacts", lines)
end)

on("course", function(r)
  if not r.ok then return end
  set_text("course", course_text(r))
end)

-- MAN: the list of commands, or one page.
on("man", function(r)
  if not r.ok then return end
  if r.topics then
    local lines = { "Commands (MAN <command> for the page):", "" }
    for _, t in ipairs(r.topics) do
      lines[#lines + 1] = string.format("  %-15s %s", t.name, t.summary)
    end
    set_text("manual", table.concat(lines, "\n"))
    return
  end
  local title = r.name
  if r.aliases and #r.aliases > 0 then title = title .. " (also " .. table.concat(r.aliases, ", ") .. ")" end
  local text = title .. ": " .. r.summary .. "\n\nUsage: " .. r.usage .. "\n\n" .. r.text
  if r.seeAlso and #r.seeAlso > 0 then text = text .. "\n\nSee also: " .. table.concat(r.seeAlso, ", ") end
  set_text("manual", text)
end)

on("*", function(r)
  if r.ok then
    local text = "OK: " .. r.cmd
    if r.status == "pending" then
      text = text .. "  (pending - " .. table.concat(r.confirm, ", ") .. " to confirm)"
    end
    -- What the nav computer says about an order (e.g. adding the destination's radius to a warp range).
    if r.messages then
      for _, m in ipairs(r.messages) do text = text .. "\nNav: " .. m end
    end
    set_text("status", text)
  else
    set_text("status", string.format("%s failed: %s\n%s", r.cmd, r.error.code, r.error.message))
  end
end)

-- Channels (ADR 006) ---------------------------------------------------------------------------------
-- Each handler gets the whole entry; the channel's own fields are in entry.data.

on_channel("nav", function(e)
  local m = e.data
  local text = course_text(m)
  set_text("course", text)
  set_text("overview", text)
  local task = task_lines(m)
  for _, v in ipairs(TASK_VIEWS) do set_items("task_" .. v, task) end
  local log = {}
  for _, h in ipairs(m.orders or {}) do
    log[#log + 1] = { text = string.format("%-12s %-9s %s%s", ago(h.agoS), h.verb, task_phrase(h.order), h.active and "   (active)" or ""),
      style = h.active and "bold" or nil }
  end
  if #log == 0 then log[1] = { text = "No orders since this system became active.", style = "dim" } end
  set_items("orders", log)
  local first = own_km == nil
  own_km = m.km
  show_chart()
  if first then show_system() end -- ranges from the ship; later CH1 pushes keep them current
end)

on_channel("ch1", function(e)
  ch1 = e.data
  show_chart()
  show_system()
end)

on_channel("grid", function(e)
  local m = e.data
  local lines = {}
  local points = { { x = 0, y = 0, label = "", style = "self" } }
  for _, o in ipairs(m.objects) do
    local name = o.name or (o.kind and "(unidentified)") or o.id
    lines[#lines + 1] = { id = o.id, kind = o.kind or "contact", text = string.format("%-8s %-18s %14s  %s  %+8.1f m/s",
      o.kind or "contact", name, range(o.rangeKm), heading(o), o.closingMs) }
    if o.rangeKm <= m.rangeKm then
      points[#points + 1] = { x = o.relKm[1], y = o.relKm[2], label = o.name or o.id, style = o.kind or "contact" }
    end
  end
  set_items("grid", lines)
  set_plot("plot", { range_km = m.rangeKm, points = points })
end)
