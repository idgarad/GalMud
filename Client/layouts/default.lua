-- GalMud default layout (reference client).
-- A layout only presents data: it declares windows and macro buttons, and turns server replies
-- (JSON, see Server/README.md) into window content. It cannot send commands or touch files.
--
-- API:
--   window{ id = "...", title = "...", kind = "text" | "list" }
--   button{ label = "...", command = "..." }
--   on("<cmd>", function(reply) ... end)   -- "*" receives every reply after its own handler
--   set_text("<window id>", "text")
--   set_items("<window id>", { "line 1", "line 2" })
--   print(value)                            -- writes to the client log
-- JSON null arrives as nil, so a field the server sent as null is simply missing.

window{ id = "ship",     title = "Ship",      kind = "text" }
window{ id = "status",   title = "Status",    kind = "text" }
window{ id = "channel1", title = "Channel 1", kind = "list" }
window{ id = "contacts", title = "Contacts",  kind = "list" }

button{ label = "Where", command = "WHERE" }
button{ label = "List",  command = "LIST" }
button{ label = "Scan",  command = "SCAN" }

local AU_KM = 149597870.7

local function range(km)
  if km >= 1e6 then
    return string.format("%.3f AU", km / AU_KM)
  end
  return string.format("%.1f km", km)
end

local function heading(o)
  return string.format("B%05.1f P%+05.1f", o.bearing, o.pitch)
end

on("logon", function(r)
  if not r.ok then return end
  set_text("ship", string.format("%s  (%s hull, id %d)", r.ship.name or "(unnamed)", r.ship.hull, r.ship.id))
  set_items("channel1", {})
  set_items("contacts", {})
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
    lines[#lines + 1] = string.format("%2d  %-8s %-18s %14s  %s",
      o.index, o.kind, o.name or "(unidentified)", range(o.rangeKm), heading(o))
  end
  set_items("channel1", lines)
end)

on("scan", function(r)
  if not r.ok then return end
  local lines = {}
  for _, c in ipairs(r.contacts) do
    lines[#lines + 1] = string.format("%2d  %-12s %14s  %s  [%s]",
      c.index, c.id, range(c.rangeKm), heading(c), c.source)
  end
  if #lines == 0 then
    lines[1] = string.format("No contacts within %s.", range(r.maxRangeKm))
  end
  set_items("contacts", lines)
end)

on("*", function(r)
  if r.ok then
    set_text("status", "OK: " .. r.cmd)
  else
    set_text("status", string.format("%s failed: %s\n%s", r.cmd, r.error.code, r.error.message))
  end
end)
