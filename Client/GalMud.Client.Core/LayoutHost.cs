using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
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
        ("command", "Command"), ("navigation", "Navigation"), ("tactical", "Tactical"),
        ("engineering", "Engineering"), ("operations", "Operations"),
    };

    private const int HookInstructionInterval = 10_000;

    private readonly Lua _lua = new();
    private readonly TimeSpan _budget;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan _deadline = TimeSpan.MaxValue;
    private readonly List<LayoutWindow> _windows = new();
    private readonly List<MacroButton> _buttons = new();
    private readonly Dictionary<string, LuaFunction> _handlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LuaFunction> _feedHandlers = new(StringComparer.Ordinal);
    private readonly List<LayoutView> _views = ViewIds.Select(v => new LayoutView(v.Id, v.Title)).ToList();
    private bool _loaded;

    public LayoutHost(TimeSpan? budget = null)
    {
        _budget = budget ?? DefaultBudget;
        _lua.State.Encoding = System.Text.Encoding.UTF8;

        foreach (var name in RemovedGlobals) _lua[name] = null;

        _lua["view"] = (Action<LuaTable>)DeclareView;
        _lua["window"] = (Action<LuaTable>)DeclareWindow;
        _lua["on_feed"] = (Action<string, LuaFunction>)RegisterFeedHandler;
        _lua["set_plot"] = (Action<string, LuaTable?>)SetPlot;
        _lua["button"] = (Action<LuaTable>)DeclareButton;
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

    /// <summary>Every feed any view declares, in declaration order, once each. The client subscribes to these.</summary>
    public IReadOnlyList<string> Feeds => _views.SelectMany(v => v.Feeds).Distinct(StringComparer.Ordinal).ToList();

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
    /// Passes a pushed feed message to the <c>on_feed</c> handler for its <c>feed</c>, if there is one.
    /// Returns the errors raised.
    /// </summary>
    public IReadOnlyList<string> DispatchFeed(string pushJson) => Deliver(pushJson, "feed", _feedHandlers, null, "feed message");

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

    // view{ id = "navigation", feeds = { "nav", "grid" } }
    private void DeclareView(LuaTable spec)
    {
        var view = _views.Single(v => v.Id == ViewOf(spec["id"] as string ?? throw new ArgumentException("view: 'id' is required"), "view"));
        var feeds = new List<string>();
        if (spec["feeds"] is LuaTable list)
            foreach (var feed in ArrayValues(list))
                feeds.Add(feed as string is { Length: > 0 } f ? f.ToLowerInvariant() : throw new ArgumentException($"view '{view.Id}': feeds must be names"));
        view.Feeds = feeds.Distinct(StringComparer.Ordinal).ToList();
    }

    // window{ id = "ship", title = "Ship", kind = "text" | "list" | "plot", view = "command" }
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
            _ => throw new ArgumentException($"window '{id}': kind must be \"text\", \"list\" or \"plot\", not \"{kindText}\""),
        };
        _windows.Add(new LayoutWindow(id, spec["title"] as string ?? id, kind, ViewOf(spec["view"] as string, $"window '{id}'")));
    }

    // button{ label = "Scan", command = "SCAN", view = "command" }
    private void DeclareButton(LuaTable spec)
    {
        var label = RequiredString(spec, "label", "button");
        _buttons.Add(new MacroButton(label, RequiredString(spec, "command", "button"), ViewOf(spec["view"] as string, $"button '{label}'")));
    }

    private static string ViewOf(string? id, string what)
    {
        id ??= DefaultView;
        return ViewIds.Any(v => v.Id == id) ? id
            : throw new ArgumentException($"{what}: unknown view '{id}' (views: {string.Join(", ", ViewIds.Select(v => v.Id))})");
    }

    // on_feed("nav", function(msg) ... end)
    private void RegisterFeedHandler(string feed, LuaFunction handler)
    {
        if (_feedHandlers.Remove(feed, out var old)) old.Dispose();
        _feedHandlers[feed] = handler;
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

    private void SetText(string id, object? text) =>
        Window(id).SetText(Convert.ToString(text, CultureInfo.InvariantCulture) ?? "");

    private void SetItems(string id, LuaTable? items)
    {
        var list = new List<string>();
        if (items is not null)
        {
            // Array part in index order; non-integer keys are ignored.
            var ordered = new SortedDictionary<long, string>();
            foreach (KeyValuePair<object, object> kv in items)
                if (kv.Key is long i)
                    ordered[i] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? "";
            list.AddRange(ordered.Values);
        }
        Window(id).SetItems(list);
    }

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
        foreach (var h in _handlers.Values.Concat(_feedHandlers.Values)) h.Dispose();
        _handlers.Clear();
        _feedHandlers.Clear();
        _lua.Dispose();
    }
}
