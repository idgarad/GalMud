namespace GalMud.Client.Core;

/// <summary>
/// One client console: a server connection, the raw log and a layout. Every surface of the client
/// (the desktop app, the command-line runner, the tests) drives the game through this class.
/// After a successful LOGON it subscribes to the feeds the layout's views declare, and passes pushed feed
/// messages to the layout as they arrive (ADR 005).
/// </summary>
public sealed class ClientSession : IAsyncDisposable
{
    public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private GameConnection? _connection;
    // Replies and pushes arrive on different threads; the layout runs one handler at a time.
    private readonly object _layoutLock = new();
    // A failing feed handler would fail on every push: report each distinct error once.
    private readonly HashSet<string> _reportedFeedErrors = new(StringComparer.Ordinal);

    /// <param name="layout">A loaded layout. The session owns it from now on.</param>
    public ClientSession(LayoutHost layout)
    {
        Layout = layout;
        Layout.Output += text => Log.Add(LogKind.Client, "Layout: " + text);
    }

    public RawLog Log { get; } = new();
    public LayoutHost Layout { get; }
    public bool IsConnected => _connection?.IsOpen == true;

    /// <summary>Creates a session with a layout loaded from a script file.</summary>
    /// <exception cref="LayoutException">The layout failed to load.</exception>
    public static ClientSession FromLayoutFile(string path)
    {
        var layout = new LayoutHost();
        try
        {
            layout.Load(File.ReadAllText(path), Path.GetFileName(path));
            return new ClientSession(layout);
        }
        catch
        {
            layout.Dispose();
            throw;
        }
    }

    /// <summary>Connects to the server, replacing any existing connection. Failures are logged, not thrown.</summary>
    public async Task<bool> ConnectAsync(Uri uri, CancellationToken ct = default)
    {
        try
        {
            return await AttachAsync(await GameConnection.ConnectAsync(uri, ct), uri.ToString());
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.Add(LogKind.Client, $"Could not connect to {uri}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Uses an already-open connection (tests use an in-memory one).</summary>
    public async Task<bool> AttachAsync(GameConnection connection, string description)
    {
        await DisconnectAsync(log: false);
        _connection = connection;
        connection.Pushed += OnPushed;
        connection.Closed += OnClosed;
        Log.Add(LogKind.Client, $"Connected to {description}.");
        return true;
    }

    public async Task DisconnectAsync(bool log = true)
    {
        if (_connection is null) return;
        _connection.Pushed -= OnPushed;
        _connection.Closed -= OnClosed; // a disconnect the pilot asked for is logged below, not as a loss
        await _connection.DisposeAsync();
        _connection = null;
        if (log) Log.Add(LogKind.Client, "Disconnected.");
    }

    /// <summary>
    /// Sends one command, logs it and its reply, and passes the reply to the layout.
    /// Errors (no connection, timeout, closed socket, layout errors) are logged, never thrown.
    /// </summary>
    public async Task ExecuteAsync(string command, CancellationToken ct = default)
    {
        command = command.Trim();
        if (command.Length == 0) return;

        await _gate.WaitAsync(ct);
        try
        {
            if (await SendAndDispatchAsync(command, ct) is { } reply && IsSuccessfulLogon(reply))
            {
                foreach (var channel in Layout.Channels)
                    if (await SendAndDispatchAsync("SUBSCRIBE " + channel.ToUpperInvariant(), ct) is null) break;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Sends one command, logs it and its reply, and gives the reply to the layout. Null if nothing came back.</summary>
    private async Task<string?> SendAndDispatchAsync(string command, CancellationToken ct)
    {
        if (_connection is not { IsOpen: true } connection)
        {
            Log.Add(LogKind.Client, "Not connected.");
            return null;
        }

        Log.Add(LogKind.Sent, Redaction.ForLog(command));
        string reply;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(ReplyTimeout);
            try
            {
                reply = await connection.SendAsync(command, timeout.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var reason = ex is OperationCanceledException ? $"no reply within {ReplyTimeout.TotalSeconds:0} s" : ex.Message;
                Log.Add(LogKind.Client, $"Connection lost: {reason}");
                await DisconnectAsync(log: false);
                return null;
            }
        }

        Log.Add(LogKind.Received, reply);
        IReadOnlyList<string> errors;
        lock (_layoutLock) errors = Layout.Dispatch(reply);
        foreach (var error in errors)
            Log.Add(LogKind.Client, "Layout error: " + error);
        return reply;
    }

    /// <summary>The connection ended without the pilot asking (INC-013). Raised on the connection's reader thread.</summary>
    public event Action? ConnectionClosed;

    private void OnClosed(string reason)
    {
        Log.Add(LogKind.Client, reason);
        ConnectionClosed?.Invoke();
    }

    private void OnPushed(string message)
    {
        Log.Add(LogKind.Feed, message);
        IReadOnlyList<string> errors;
        lock (_layoutLock) errors = Layout.DispatchChannel(message);
        foreach (var error in errors)
        {
            bool first;
            lock (_reportedFeedErrors) first = _reportedFeedErrors.Add(error);
            if (first) Log.Add(LogKind.Client, "Layout error: " + error + " (reported once)");
        }
    }

    private static bool IsSuccessfulLogon(string reply)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(reply);
            var root = doc.RootElement;
            return root.ValueKind == System.Text.Json.JsonValueKind.Object
                   && root.TryGetProperty("cmd", out var cmd) && cmd.ValueEquals("logon")
                   && root.TryGetProperty("ok", out var ok) && ok.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>Sends a macro button's command, exactly as the layout declared it.</summary>
    public Task PressAsync(MacroButton button, CancellationToken ct = default) => ExecuteAsync(button.Command, ct);

    /// <summary>Sends a menu entry's command (INC-011), as the layout built it for the object. A submenu sends nothing.</summary>
    public Task ChooseAsync(MenuEntry entry, CancellationToken ct = default) =>
        entry.Command is { } command ? ExecuteAsync(command, ct) : Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync(log: false);
        Layout.Dispose();
        _gate.Dispose();
    }
}
