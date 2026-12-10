using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace GalMud.Server.Protocol;

/// <summary>
/// The game endpoint. Each WebSocket text message is one command; each command gets exactly one
/// JSON text message in reply, in order. Messages over <see cref="MaxCommandBytes"/> close the
/// connection with "message too big", so a client cannot make the server buffer without limit.
/// </summary>
public static class WebSocketEndpoint
{
    /// <summary>Upper bound for one command message. Commands are short text lines.</summary>
    public const int MaxCommandBytes = 4096;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>How often subscribed feeds are pushed (ADR 005).</summary>
    public static readonly TimeSpan FeedInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>The close reason sent to every session when the server stops (INC-013).</summary>
    public const string ShutdownReason = "Server shutting down.";

    /// <summary>How long a client has to answer the server's close before the connection is cut.</summary>
    public static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Accepts the WebSocket and runs the session until the client closes or the server stops, then closes the
    /// session. When <paramref name="serverStopping"/> fires, the session is evicted (INC-013): feeds stop, a
    /// 1001 "going away" close is sent with <see cref="ShutdownReason"/>, commands are no longer taken, and a
    /// client that does not answer within <see cref="CloseGrace"/> is cut off. Either way the session then
    /// releases its system, as on a normal disconnect.
    /// </summary>
    public static async Task HandleAsync(HttpContext context, GameSession session, ILogger logger, CancellationToken serverStopping)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        // Cancelled when the client goes away, or when an evicted client has not answered the close in time.
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var ct = abort.Token;
        var buffer = new byte[MaxCommandBytes];

        // Replies and pushes share the socket: one sender at a time, so a push never lands inside a reply.
        using var sendLock = new SemaphoreSlim(1, 1);
        async Task Send(Func<Task> send)
        {
            await sendLock.WaitAsync(ct);
            try { await send(); }
            finally { sendLock.Release(); }
        }
        Task SendJson(object message) =>
            Send(() => socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, Json), WebSocketMessageType.Text, true, ct));

        using var feedStop = CancellationTokenSource.CreateLinkedTokenSource(ct, serverStopping);
        var feeds = RunFeedsAsync(session, SendJson, logger, feedStop.Token);

        // Eviction sends the close rather than cancelling the receive: cancelling a WebSocket receive aborts the
        // socket, and no close could be sent after it. The receive loop below then sees the client's answer.
        async Task EvictAsync()
        {
            try
            {
                await feeds; // stopped by serverStopping; no push may follow the close
                await Send(() => socket.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, ShutdownReason, ct));
                abort.CancelAfter(CloseGrace);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
                // The connection is already going.
            }
        }
        Task? eviction = null;
        var onStopping = serverStopping.Register(() => eviction = EvictAsync());

        try
        {
            // CloseSent: evicted, waiting for the client's answer.
            while (socket.State is WebSocketState.Open or WebSocketState.CloseSent)
            {
                var total = 0;
                WebSocketReceiveResult received;
                do
                {
                    if (total == buffer.Length)
                    {
                        await Send(() => socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "Command too long.", ct));
                        return;
                    }
                    received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, total, buffer.Length - total), ct);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        // Answer a close the client started; one that answers an eviction needs nothing more.
                        if (socket.State == WebSocketState.CloseReceived)
                            await Send(() => socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct));
                        return;
                    }
                    total += received.Count;
                } while (!received.EndOfMessage);

                if (received.MessageType != WebSocketMessageType.Text)
                {
                    await Send(() => socket.CloseAsync(WebSocketCloseStatus.InvalidMessageType, "Text commands only.", ct));
                    return;
                }

                // Once evicted, commands still in flight from the client are dropped: no reply may follow the close.
                if (serverStopping.IsCancellationRequested) continue;

                var reply = await session.HandleAsync(Encoding.UTF8.GetString(buffer, 0, total), ct);
                await SendJson(reply);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Client went away or server is stopping: nothing to clean up beyond the socket.
        }
        catch (WebSocketException ex)
        {
            logger.LogInformation(ex, "WebSocket session ended abnormally.");
        }
        finally
        {
            onStopping.Dispose(); // waits for a running callback, so eviction is set if it started
            feedStop.Cancel();
            await feeds;
            if (eviction is not null) await eviction;
            // The player's presence ends with the connection; the last one out freezes the system.
            await session.CloseAsync();
        }
    }

    /// <summary>Pushes the session's subscribed feeds every <see cref="FeedInterval"/> until stopped.</summary>
    private static async Task RunFeedsAsync(GameSession session, Func<object, Task> send, ILogger logger, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(FeedInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try
                {
                    foreach (var push in await session.BuildPushesAsync(stop))
                        await send(push);
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not WebSocketException)
                {
                    logger.LogError(ex, "Building or sending a feed push failed.");
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
            // The connection is closing.
        }
    }
}
