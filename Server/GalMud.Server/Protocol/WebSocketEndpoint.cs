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

    /// <summary>Accepts the WebSocket and runs the session until the client closes or the server stops, then closes the session.</summary>
    public static async Task HandleAsync(HttpContext context, GameSession session, ILogger logger)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var ct = context.RequestAborted;
        var buffer = new byte[MaxCommandBytes];

        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var total = 0;
                WebSocketReceiveResult received;
                do
                {
                    if (total == buffer.Length)
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "Command too long.", ct);
                        return;
                    }
                    received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, total, buffer.Length - total), ct);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct);
                        return;
                    }
                    total += received.Count;
                } while (!received.EndOfMessage);

                if (received.MessageType != WebSocketMessageType.Text)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.InvalidMessageType, "Text commands only.", ct);
                    return;
                }

                var reply = await session.HandleAsync(Encoding.UTF8.GetString(buffer, 0, total), ct);
                await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(reply, Json), WebSocketMessageType.Text, true, ct);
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
            // The player's presence ends with the connection; the last one out freezes the system.
            await session.CloseAsync();
        }
    }
}
