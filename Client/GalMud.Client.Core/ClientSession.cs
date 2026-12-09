namespace GalMud.Client.Core;

/// <summary>
/// One client console: a server connection, the raw log and a layout. Every surface of the client
/// (the desktop app, the command-line runner, the tests) drives the game through this class.
/// </summary>
public sealed class ClientSession : IAsyncDisposable
{
    public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private GameConnection? _connection;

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
        Log.Add(LogKind.Client, $"Connected to {description}.");
        return true;
    }

    public async Task DisconnectAsync(bool log = true)
    {
        if (_connection is null) return;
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
            if (_connection is not { IsOpen: true } connection)
            {
                Log.Add(LogKind.Client, "Not connected.");
                return;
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
                    return;
                }
            }

            Log.Add(LogKind.Received, reply);
            foreach (var error in Layout.Dispatch(reply))
                Log.Add(LogKind.Client, "Layout error: " + error);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Sends a macro button's command, exactly as the layout declared it.</summary>
    public Task PressAsync(MacroButton button, CancellationToken ct = default) => ExecuteAsync(button.Command, ct);

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync(log: false);
        Layout.Dispose();
        _gate.Dispose();
    }
}
