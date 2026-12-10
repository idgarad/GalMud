using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaHookMask = KeraLua.LuaHookMask;
using NLua;
using NLua.Exceptions;
using Lua = NLua.Lua;
using LuaFunction = NLua.LuaFunction;

namespace GalMud.Client.Core;

/// <summary>
/// Runs one Lua layout script (ADR 003). The script fills the views (INC-006) with windows and macro buttons,
/// declares the feeds each view uses, and registers handlers that turn server replies and pushed feed messages
/// (ADR 005) into window content. Scripts are presentation only: they cannot send
/// commands, and they run in a sandbox with no file, OS, network, module loading or reflection access.
/// Every call into the script has a time budget; a script that exceeds it is stopped with an error.
/// Not thread-safe: call from one thread at a time.
/// </summary>
public sealed class LayoutHost : IDisposable
{
    public static readonly TimeSpan DefaultBudget = TimeSpan.FromSeconds(1);

    /// <summary>Globals removed before any script runs.</summary>
    public static readonly IReadOnlyList<string> RemovedGlobals = new[]
    {
        "os", "io", "package", "require", "dofile", "loadfile", "load", "debug", "collectgarbage", "luanet", "import",
    };

    /// <summary>Handler name that receives every reply, after the handler for its <c>cmd</c>.</summary>
    public const string AnyReply = "*";

    /// <summary>The view windows and buttons go to when the layout names none.</summary>
    public const string DefaultView = "command";

    /// <summary>The views, in tab order (product.md, LCI). Fixed: a view is the unit that will be granted.</summary>
    public static readonly IReadOnlyList<(string Id, string Title)> ViewIds = new[]
    {
        ("command", "Command"), ("navigation", "Navigation"), ("cartography", "Stellar Cartography"), ("tactical", "Tactical"),
        ("engineering", "Engineering"), ("operations", "Operations"),
    };

    /// <summary>The placeholder a menu command may use; it becomes the object's id.</summary>
    public const string IdPlaceholder = "{id}";

    /// <summary>How deep menus may nest.</summary>
    public const int MaxMenuDepth = 4;

    // An object id as the server gives it (body:2, beacon:1, contact:3). Only these go into commands.
    private static readonly Regex PlainId = new("^[a-z]+:[0-9]+$", RegexOptions.CultureInvariant);
    private static readonly Regex Placeholder = new(@"\{[^}]*\}", RegexOptions.CultureInvariant);

    private const int HookInstructionInterval = 10_000;

    private readonly Lua _lua = new();
    private readonly TimeSpan _budget;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan _deadline = TimeSpan.MaxValue;
    private readonly List<LayoutWindow> _windows = new();
    private readonly List<MacroButton> _buttons = new();
    // Declared menus: the kinds they apply to (null: every kind) and their entries, with {id} unfilled.
    private readonly List<(HashSet<string>? Kinds, IReadOnlyList<MenuEntry> Items)> _menus = new();
    private readonly Dictionary<string, LuaFunction> _handlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LuaFunction> _channelHandlers = new(StringComparer.Ordinal);
    // Log windows (INC-023): their filter and format functions, and their lines with the time and seq of each.
    private sealed class LogState
    {
        public required LayoutWindow Window { get; init; }
        public LuaFunction? Filter { get; init; }
        public required LuaFunction Format { get; init; }
        public int Max { get; init; }
        public List<(string Utc, long Seq, ListItem Item)> Lines { get; } = new();
    }
    private readonly List<LogState> _logs = new();
    private readonly List<LayoutView> _views = ViewIds.Select(v => new LayoutView(v.Id, v.Title)).ToList();
    private bool _loaded;

    public LayoutHost(TimeSpan? budget = null)
    {
        _budget = budget ?? DefaultBudget;
        _lua.State.Encoding = System.Text.Encoding.UTF8;

        foreach (var name in RemovedGlobals) _lua[name] = null;

        _lua["view"] = (Action<LuaTable>)DeclareView;
        _lua["window"] = (Action<LuaTable>)DeclareWindow;
        _lua["on_channel"] = (Action<string, LuaFunction>)RegisterChannelHandler;
        _lua["set_plot"] = (Action<string, LuaTable?>)SetPlot;
        _lua["set_chart"] = (Action<string, LuaTable?>)SetChart;
        _lua["button"] = (Action<LuaTable>)DeclareButton;
        _lua["menu"] = (Action<LuaTable>)DeclareMenu;
        _lua["on"] = (Action<string, LuaFunction>)RegisterHandler;
        _lua["set_text"] = (Action<string, object?>)SetText;
        _lua["set_items"] = (Action<string, LuaTable?>)SetItems;
        _lua["print"] = (Action<object?>)(v => Output?.Invoke(Convert.ToString(v, CultureInfo.InvariantCulture) ?? "nil"));

        _lua.SetDebugHook(LuaHookMask.Count, HookInstructionInterval);
        _lua.DebugHook += (_, _) =>
        {
            if (_clock.Elapsed > _deadline)
                _lua.State.Error($"layout script exceeded its time budget of {_budget.TotalMilliseconds:0} ms");
        };
    }

    public IReadOnlyList<LayoutWindow> Windows => _windows;
    public IReadOnlyList<MacroButton> Buttons => _buttons;
    public IReadOnlyList<LayoutView> Views => _views;

    /// <summary>
    /// Every channel any view declares or any log window draws on, in declaration order, once each. The client
    /// subscribes to these.
    /// </summary>
    public IReadOnlyList<string> Channels => _views.SelectMany(v => v.Channels).Concat(_logs.SelectMany(l => l.Window.Sources))
        .Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Text the script printed. Shown in the client log.</summary>
    public event Action<string>? Output;

    /// <summary>Runs the layout script once. A layout can be loaded only once per host.</summary>
    /// <exception cref="LayoutException">The script failed or ran past its budget.</exception>
    public void Load(string script, string chunkName)
    {
        if (_loaded) throw new InvalidOperationException("A layout is already loaded.");
        _loaded = true;
        try
        {
            Run(() => _lua.DoString(script, chunkName));
        }
        catch (LuaException ex)
        {
            throw new LayoutException($"Layout '{chunkName}' failed: {Describe(ex)}", ex);
        }
    }

    /// <summary>
    /// Passes a reply to the handler for its <c>cmd</c>, then to the <see cref="AnyReply"/> handler.
    /// Returns the errors raised by handlers; an error never stops later handlers or later replies.
    /// </summary>
    public IReadOnlyList<string> Dispatch(string replyJson) => Deliver(replyJson, "cmd", _handlers, AnyReply, "reply");

    /// <summary>
    /// Passes a channel entry (ADR 006) to the <c>on_channel</c> handler for its <c>channel</c>, if there is one,
    /// and to every log window that draws on that channel. Returns the errors raised.
    /// </summary>
    public IReadOnlyList<string> DispatchChannel(string entryJson) => Deliver(entryJson, "channel", _channelHandlers, null, "channel entry");

    private IReadOnlyList<string> Deliver(string json, string key, Dictionary<string, LuaFunction> handlers, string? any, string what)
    {
        var errors = new List<string>();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            errors.Add($"{what} is not JSON: {ex.Message}");
            return errors;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{what} is not a JSON object");
                return errors;
            }
            var cmd = doc.RootElement.TryGetProperty(key, out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()! : "";

            var created = new List<LuaTable>();
            try
            {
                var reply = (LuaTable)ToLua(doc.RootElement, created)!;
                foreach (var name in any is null ? new[] { cmd } : new[] { cmd, any })
                {
                    if (!handlers.TryGetValue(name, out var handler)) continue;
                    try
                    {
                        Run(() => handler.Call(reply));
                    }
                    catch (LuaException ex)
                    {
                        errors.Add($"handler '{name}': {Describe(ex)}");
                    }
                }
                if (key == "channel") ToLogs(cmd, doc.RootElement, reply, errors);
            }
            finally
            {
                foreach (var t in created) t.Dispose();
            }
        }
        return errors;
    }

    /// <summary>An error from C# API code arrives wrapped; its own message is the useful one.</summary>
    private static string Describe(LuaException ex) => ex.InnerException?.Message ?? ex.Message;

    private void Run(Action action)
    {
        _deadline = _clock.Elapsed + _budget;
        try { action(); }
        finally { _deadline = TimeSpan.MaxValue; }
    }

    // --- Script API -------------------------------------------------------------------------------

    // view{ id = "navigation", channels = { "nav", "grid" } }
    private void DeclareView(LuaTable spec)
    {
        var view = _views.Single(v => v.Id == ViewOf(spec["id"] as string ?? throw new ArgumentException("view: 'id' is required"), "view"));
        view.Channels = Names(spec["channels"], $"view '{view.Id}': channels");
    }

    private static List<string> Names(object? value, string what)
    {
        var names = new List<string>();
        if (value is LuaTable list)
            foreach (var item in ArrayValues(list))
                names.Add(item as string is { Length: > 0 } n ? n.ToLowerInvariant() : throw new ArgumentException($"{what} must be names"));
        else if (value is not null)
            throw new ArgumentException($"{what} must be a list of names");
        return names.Distinct(StringComparer.Ordinal).ToList();
    }

    // A log window (INC-023): one line per entry from its sources that passes the filter, newest last.
    //   window{ id = "events", kind = "log", sources = { "nav", "grid" }, max = 200,
    //           filter = function(entry) return true end, format = function(entry) return "text" or { text = ..., style = ... } end }
    private void DeclareLog(LayoutWindow window, LuaTable spec)
    {
        var sources = Names(spec["sources"], $"window '{window.Id}': sources");
        if (sources.Count == 0) throw new ArgumentException($"window '{window.Id}': a log needs 'sources', the channels it draws on");
        var format = spec["format"] as LuaFunction ?? throw new ArgumentException($"window '{window.Id}': a log needs a 'format' function");
        var filter = spec["filter"] switch
        {
            null => null,
            LuaFunction f => f,
            _ => throw new ArgumentException($"window '{window.Id}': 'filter' must be a function"),
        };
        var max = Number(spec["max"]) is { } m ? (int)m : 200;
        if (max < 1) throw new ArgumentException($"window '{window.Id}': 'max' must be at least 1");
        window.Sources = sources;
        _logs.Add(new LogState { Window = window, Filter = filter, Format = format, Max = max });
    }

    // Each log window drawing on the entry's channel: filter, format, and insert in time order (then seq).
    private void ToLogs(string channel, JsonElement root, LuaTable entry, List<string> errors)
    {
        var utc = root.TryGetProperty("utc", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString()! : "";
        var seq = root.TryGetProperty("seq", out var q) && q.ValueKind == JsonValueKind.Number ? q.GetInt64() : 0;
        foreach (var log in _logs.Where(l => l.Window.Sources.Contains(channel)))
        {
            try
            {
                object?[]? kept = null;
                if (log.Filter is { } filter) Run(() => kept = filter.Call(entry));
                if (kept is not null && (kept.Length == 0 || kept[0] is null or false)) continue;
                object?[]? formatted = null;
                Run(() => formatted = log.Format.Call(entry));
                if (formatted is not { Length: > 0 } || formatted[0] is null) continue;
                var item = ItemOf(formatted[0], log.Window.Id);
                var at = log.Lines.FindLastIndex(l => string.CompareOrdinal(l.Utc, utc) < 0 || (l.Utc == utc && l.Seq <= seq)) + 1;
                log.Lines.Insert(at, (utc, seq, item));
                if (log.Lines.Count > log.Max) log.Lines.RemoveRange(0, log.Lines.Count - log.Max);
                log.Window.SetItems(log.Lines.Select(l => l.Item).ToList());
            }
            catch (Exception ex) when (ex is LuaException or ArgumentException)
            {
                errors.Add($"log '{log.Window.Id}': {(ex is LuaException le ? Describe(le) : ex.Message)}");
            }
        }
    }

    // window{ id = "ship", title = "Ship", kind = "text" | "list" | "plot" | "chart" | "banner", view = "command" }
    private void DeclareWindow(LuaTable spec)
    {
        var id = RequiredString(spec, "id", "window");
        if (_windows.Any(w => w.Id == id)) throw new ArgumentException($"window '{id}' is declared twice");
        var kindText = spec["kind"] as string ?? "text";
        var kind = kindText switch
        {
            "text" => WindowKind.Text,
            "list" => WindowKind.List,
            "plot" => WindowKind.Plot,
            "chart" => WindowKind.Chart,
            "banner" => WindowKind.Banner,
            "log" => WindowKind.Log,
            _ => throw new ArgumentException($"window '{id}': kind must be \"text\", \"list\", \"plot\", \"chart\", \"banner\" or \"log\", not \"{kindText}\""),
        };
        var window = new LayoutWindow(id, spec["title"] as string ?? id, kind, ViewOf(spec["view"] as string, $"window '{id}'"));
        if (kind == WindowKind.Log) DeclareLog(window, spec);
        _windows.Add(window);
    }

    // button{ label = "Scan", command = "SCAN", view = "command" }
    private void DeclareButton(LuaTable spec)
    {
        var label = RequiredString(spec, "label", "button");
        _buttons.Add(new MacroButton(label, RequiredString(spec, "command", "button"), ViewOf(spec["view"] as string, $"button '{label}'")));
    }

    // menu{ kind = "beacon" | { "planet", "moon" } | "*", items = {
    //   { label = "Warp to", items = { { label = "0 m", command = "WARPTO {id} AT 0m" } } } } }
    private void DeclareMenu(LuaTable spec)
    {
        HashSet<string>? kinds = spec["kind"] switch
        {
            "*" => null,
            string k when k.Length > 0 => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { k },
            LuaTable list => ArrayValues(list).Select(k => k as string is { Length: > 0 } s && s != "*" ? s
                    : throw new ArgumentException("menu: each kind must be a name"))
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            _ => throw new ArgumentException("menu: 'kind' is required: a kind, a list of kinds, or \"*\" for every kind"),
        };
        if (kinds is { Count: 0 }) throw new ArgumentException("menu: 'kind' lists no kinds");
        _menus.Add((kinds, MenuItems(spec["items"], "menu", 1)));
    }

    private static IReadOnlyList<MenuEntry> MenuItems(object? value, string where, int depth)
    {
        if (depth > MaxMenuDepth) throw new ArgumentException($"{where}: menus nest at most {MaxMenuDepth} deep");
        if (value is not LuaTable table) throw new ArgumentException($"{where}: 'items' must be a list of entries");
        var items = new List<MenuEntry>();
        foreach (var item in ArrayValues(table))
        {
            if (item is not LuaTable entry) throw new ArgumentException($"{where}: each entry must be a table");
            var label = RequiredString(entry, "label", $"{where}: an entry");
            var at = $"{where} > '{label}'";
            var command = entry["command"];
            var sub = entry["items"];
            if ((command is null) == (sub is null))
                throw new ArgumentException($"{at}: give either 'command' or 'items'");
            if (command is not null)
            {
                if (command is not string { Length: > 0 } c || c.Contains('\n') || c.Contains('\r'))
                    throw new ArgumentException($"{at}: 'command' must be one line of text");
                if (Placeholder.Matches(c).FirstOrDefault(m => m.Value != IdPlaceholder) is { } bad)
                    throw new ArgumentException($"{at}: unknown placeholder {bad.Value} (only {IdPlaceholder})");
                items.Add(new MenuEntry(label, c, Array.Empty<MenuEntry>()));
            }
            else
            {
                items.Add(new MenuEntry(label, null, MenuItems(sub, at, depth + 1)));
            }
        }
        if (items.Count == 0) throw new ArgumentException($"{where}: 'items' is empty");
        return items;
    }

    /// <summary>
    /// The menu for a list line (INC-011): the entries of every menu declared for its object's kind, or for every
    /// kind, in declaration order, with {id} filled in. Empty if the line has no object or its id is not a plain id.
    /// </summary>
    public IReadOnlyList<MenuEntry> MenuFor(ListItem item)
    {
        if (item.ObjectId is not { } id || !PlainId.IsMatch(id)) return Array.Empty<MenuEntry>();
        var kind = item.ObjectKind ?? "";
        return _menus.Where(m => m.Kinds is null || m.Kinds.Contains(kind))
            .SelectMany(m => m.Items).Select(e => Fill(e, id)).ToList();
    }

    private static MenuEntry Fill(MenuEntry e, string id) =>
        e with { Command = e.Command?.Replace(IdPlaceholder, id, StringComparison.Ordinal), Items = e.Items.Select(i => Fill(i, id)).ToList() };

    /// <summary>
    /// Finds a menu entry by path, for testing (galmud-cli --pick): <paramref name="line"/> is 1-based, and
    /// <paramref name="path"/> is labels separated by '>', matched without case. Returns the command.
    /// </summary>
    /// <exception cref="ArgumentException">No such window, line or entry; the message lists what there is.</exception>
    public string Pick(string windowId, int line, string path)
    {
        var window = Window(windowId);
        if (line < 1 || line > window.Entries.Count)
            throw new ArgumentException($"window '{windowId}' has {window.Entries.Count} lines, not line {line}");
        var items = MenuFor(window.Entries[line - 1]);
        if (items.Count == 0) throw new ArgumentException($"line {line} of '{windowId}' has no menu");
        MenuEntry? entry = null;
        foreach (var label in path.Split('>'))
        {
            entry = items.FirstOrDefault(e => string.Equals(e.Label, label.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"no '{label.Trim()}' in the menu (there is: {string.Join(", ", items.Select(e => e.Label))})");
            items = entry.Items;
        }
        return entry!.Command
            ?? throw new ArgumentException($"'{entry.Label}' is a submenu (it has: {string.Join(", ", entry.Items.Select(e => e.Label))})");
    }

    private static string ViewOf(string? id, string what)
    {
        id ??= DefaultView;
        return ViewIds.Any(v => v.Id == id) ? id
            : throw new ArgumentException($"{what}: unknown view '{id}' (views: {string.Join(", ", ViewIds.Select(v => v.Id))})");
    }

    // on_channel("nav", function(entry) ... end): entry has channel, owner, seq, utc, ttlS, type, source, data.
    private void RegisterChannelHandler(string channel, LuaFunction handler)
    {
        channel = channel.ToLowerInvariant();
        if (_channelHandlers.Remove(channel, out var old)) old.Dispose();
        _channelHandlers[channel] = handler;
    }

    // set_plot("grid", { range_km = 100, points = { { x = 1, y = 2, label = "1", style = "beacon" } } })
    private void SetPlot(string id, LuaTable? spec)
    {
        var window = Window(id);
        if (window.Kind != WindowKind.Plot) throw new ArgumentException($"window '{id}' is not a plot");
        if (spec is null) throw new ArgumentException("set_plot: a table is required");
        var range = Number(spec["range_km"]) is { } r && r > 0 ? r : throw new ArgumentException("set_plot: 'range_km' must be a positive number");
        var points = new List<PlotPoint>();
        if (spec["points"] is LuaTable list)
        {
            foreach (var item in ArrayValues(list))
            {
                if (item is not LuaTable p) throw new ArgumentException("set_plot: each point must be a table");
                points.Add(new PlotPoint(
                    Number(p["x"]) ?? throw new ArgumentException("set_plot: a point has no number 'x'"),
                    Number(p["y"]) ?? throw new ArgumentException("set_plot: a point has no number 'y'"),
                    p["label"] is { } label ? Convert.ToString(label, CultureInfo.InvariantCulture) ?? "" : "",
                    p["style"] as string ?? "contact"));
            }
        }
        window.SetPlot(new PlotData(range, points));
    }

    // set_chart("chart", { projection = "3d", focus = "body:2",
    //   bodies = { { id = "body:1", kind = "star", name = "Home", parent = nil, x = 0, y = 0, z = 0, radius_km = 696000 } },
    //   markers = { { x = 1, y = 2, z = 0, label = "you", style = "self" } } })
    private void SetChart(string id, LuaTable? spec)
    {
        var window = Window(id);
        if (window.Kind != WindowKind.Chart) throw new ArgumentException($"window '{id}' is not a chart");
        if (spec is null) throw new ArgumentException("set_chart: a table is required");
        var projection = spec["projection"] switch
        {
            null => ChartData.Angled,
            string p when p is ChartData.Plan or ChartData.Angled => p,
            var p => throw new ArgumentException($"set_chart: 'projection' must be \"2d\" or \"3d\", not {p}"),
        };
        var focus = spec["focus"] switch
        {
            null => null,
            string f when f.Length > 0 => f,
            _ => throw new ArgumentException("set_chart: 'focus' must be a body id"),
        };

        double Coord(LuaTable t, string key, string what) =>
            Number(t[key]) ?? throw new ArgumentException($"set_chart: {what} has no number '{key}'");
        string Text(object? value) => value is null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

        var bodies = new List<ChartBody>();
        if (spec["bodies"] is LuaTable bodyList)
        {
            foreach (var item in ArrayValues(bodyList))
            {
                if (item is not LuaTable b) throw new ArgumentException("set_chart: each body must be a table");
                var bodyId = b["id"] as string is { Length: > 0 } s ? s : throw new ArgumentException("set_chart: a body has no 'id'");
                var what = $"body '{bodyId}'";
                bodies.Add(new ChartBody(bodyId, b["kind"] as string ?? "body", Text(b["name"]), b["parent"] as string,
                    Coord(b, "x", what), Coord(b, "y", what), Coord(b, "z", what), Number(b["radius_km"])));
            }
        }
        var markers = new List<ChartMarker>();
        if (spec["markers"] is LuaTable markerList)
        {
            foreach (var item in ArrayValues(markerList))
            {
                if (item is not LuaTable m) throw new ArgumentException("set_chart: each marker must be a table");
                markers.Add(new ChartMarker(Coord(m, "x", "a marker"), Coord(m, "y", "a marker"), Coord(m, "z", "a marker"),
                    Text(m["label"]), m["style"] as string ?? "contact"));
            }
        }
        window.SetChart(new ChartData(projection, focus, bodies, markers));
    }

    private static double? Number(object? value) => value switch
    {
        long l => l,
        double d when double.IsFinite(d) => d,
        _ => null,
    };

    /// <summary>The array part of a table, in index order; other keys are ignored.</summary>
    private static IEnumerable<object> ArrayValues(LuaTable table)
    {
        var ordered = new SortedDictionary<long, object>();
        foreach (KeyValuePair<object, object> kv in table)
            if (kv.Key is long i) ordered[i] = kv.Value;
        return ordered.Values;
    }

    // on("scan", function(reply) ... end)
    private void RegisterHandler(string cmd, LuaFunction handler)
    {
        if (_handlers.Remove(cmd, out var old)) old.Dispose();
        _handlers[cmd] = handler;
    }

    // A banner's text becomes its lines (INC-021).
    private void SetText(string id, object? text)
    {
        var window = Window(id);
        var value = Convert.ToString(text, CultureInfo.InvariantCulture) ?? "";
        if (window.Kind == WindowKind.Banner)
            window.SetItems(value.Length == 0 ? Array.Empty<ListItem>() : value.Split('\n').Select(l => new ListItem(l.TrimEnd('\r'))).ToList());
        else
            window.SetText(value);
    }

    // set_items("grid", { "a line", { text = "a line", id = "beacon:1", kind = "beacon", style = "bold" } })
    private void SetItems(string id, LuaTable? items)
    {
        var list = new List<ListItem>();
        if (items is not null)
        {
            // Array part in index order; non-integer keys are ignored.
            foreach (var value in ArrayValues(items)) list.Add(ItemOf(value, id));
        }
        Window(id).SetItems(list);
    }

    // A line: a string, or a table with text and optionally id, kind and style.
    private static ListItem ItemOf(object? value, string window) => value is LuaTable t
        ? new ListItem(
            t["text"] is { } text ? Convert.ToString(text, CultureInfo.InvariantCulture) ?? ""
                : throw new ArgumentException($"set_items('{window}'): an item table needs 'text'"),
            t["id"] as string,
            t["kind"] as string,
            StyleOf(t["style"], window))
        : new ListItem(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");

    private static string? StyleOf(object? value, string window) => value switch
    {
        null => null,
        string s when ListItem.Styles.Contains(s) => s,
        _ => throw new ArgumentException(
            $"set_items('{window}'): 'style' must be {string.Join(", ", ListItem.Styles.Select(x => $"\"{x}\""))} or nil, not {value}"),
    };

    private LayoutWindow Window(string id) =>
        _windows.FirstOrDefault(w => w.Id == id) ?? throw new ArgumentException($"no window '{id}'");

    private static string RequiredString(LuaTable spec, string key, string what) =>
        spec[key] is string s && s.Length > 0 ? s : throw new ArgumentException($"{what}: '{key}' is required");

    // --- JSON to Lua ------------------------------------------------------------------------------

    /// <summary>
    /// Converts JSON to Lua values. Objects and arrays become tables (arrays 1-based); JSON null becomes nil,
    /// so a field the server sent as null is simply absent in Lua.
    /// </summary>
    private object? ToLua(JsonElement e, List<LuaTable> created)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var t = NewTable(created);
                foreach (var p in e.EnumerateObject())
                    if (ToLua(p.Value, created) is { } v) t[p.Name] = v;
                return t;
            }
            case JsonValueKind.Array:
            {
                var t = NewTable(created);
                long i = 1;
                foreach (var item in e.EnumerateArray())
                {
                    if (ToLua(item, created) is { } v) t[i] = v;
                    i++;
                }
                return t;
            }
            case JsonValueKind.String: return e.GetString();
            // Cast each branch: a bare ?: of long and double would turn every integer into a float.
            case JsonValueKind.Number: return e.TryGetInt64(out var l) ? (object)l : e.GetDouble();
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            default: return null;
        }
    }

    private LuaTable NewTable(List<LuaTable> created)
    {
        const string scratch = "__galmud_new_table";
        _lua.NewTable(scratch);
        var t = _lua.GetTable(scratch);
        _lua[scratch] = null;
        created.Add(t);
        return t;
    }

    public void Dispose()
    {
        foreach (var h in _handlers.Values.Concat(_channelHandlers.Values)) h.Dispose();
        foreach (var l in _logs) { l.Filter?.Dispose(); l.Format.Dispose(); }
        _handlers.Clear();
        _channelHandlers.Clear();
        _lua.Dispose();
    }
}
