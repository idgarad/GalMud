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
/// Runs one Lua layout script (ADR 003). The script declares windows and macro buttons and registers
/// handlers that turn server replies into window content. Scripts are presentation only: they cannot send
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

    private const int HookInstructionInterval = 10_000;

    private readonly Lua _lua = new();
    private readonly TimeSpan _budget;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan _deadline = TimeSpan.MaxValue;
    private readonly List<LayoutWindow> _windows = new();
    private readonly List<MacroButton> _buttons = new();
    private readonly Dictionary<string, LuaFunction> _handlers = new(StringComparer.Ordinal);
    private bool _loaded;

    public LayoutHost(TimeSpan? budget = null)
    {
        _budget = budget ?? DefaultBudget;
        _lua.State.Encoding = System.Text.Encoding.UTF8;

        foreach (var name in RemovedGlobals) _lua[name] = null;

        _lua["window"] = (Action<LuaTable>)DeclareWindow;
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
    public IReadOnlyList<string> Dispatch(string replyJson)
    {
        var errors = new List<string>();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(replyJson);
        }
        catch (JsonException ex)
        {
            errors.Add($"reply is not JSON: {ex.Message}");
            return errors;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                errors.Add("reply is not a JSON object");
                return errors;
            }
            var cmd = doc.RootElement.TryGetProperty("cmd", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()! : "";

            var created = new List<LuaTable>();
            try
            {
                var reply = (LuaTable)ToLua(doc.RootElement, created)!;
                foreach (var name in new[] { cmd, AnyReply })
                {
                    if (!_handlers.TryGetValue(name, out var handler)) continue;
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

    // window{ id = "ship", title = "Ship", kind = "text" | "list" }
    private void DeclareWindow(LuaTable spec)
    {
        var id = RequiredString(spec, "id", "window");
        if (_windows.Any(w => w.Id == id)) throw new ArgumentException($"window '{id}' is declared twice");
        var kindText = spec["kind"] as string ?? "text";
        var kind = kindText switch
        {
            "text" => WindowKind.Text,
            "list" => WindowKind.List,
            _ => throw new ArgumentException($"window '{id}': kind must be \"text\" or \"list\", not \"{kindText}\""),
        };
        _windows.Add(new LayoutWindow(id, spec["title"] as string ?? id, kind));
    }

    // button{ label = "Scan", command = "SCAN" }
    private void DeclareButton(LuaTable spec) =>
        _buttons.Add(new MacroButton(RequiredString(spec, "label", "button"), RequiredString(spec, "command", "button")));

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
        foreach (var h in _handlers.Values) h.Dispose();
        _handlers.Clear();
        _lua.Dispose();
    }
}
