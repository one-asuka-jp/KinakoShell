using System.IO;
using Microsoft.AspNetCore.Http;
using System.Net.WebSockets;

namespace KinakoShell;

// One authenticated publisher slot. The read side needs the random room id.
// The relay has no endpoint credentials and never parses the inner protocol.
internal sealed class E2Relay
{
    sealed class Room(Guid id)
    {
        public Guid Id => id;
        public TaskCompletionSource<WebSocket> Viewer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    Room? current;
    public async Task Handle(HttpContext context, bool publisher)
    {
        if (!context.WebSockets.IsWebSocketRequest ||
            !Guid.TryParseExact(context.Request.Query["room"], "N", out var id))
        { context.Response.StatusCode = 400; return; }
        var ct = context.RequestAborted;
        if (!publisher)
        {
            var room = Volatile.Read(ref current);
            if (room?.Id != id || room.Viewer.Task.IsCompleted) { context.Response.StatusCode = 404; return; }
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            if (!room.Viewer.TrySetResult(socket)) return;
            try { await room.Done.Task.WaitAsync(ct); }
            catch (OperationCanceledException) { }
            return;
        }
        var entry = new Room(id);
        if (Interlocked.CompareExchange(ref current,entry,null) != null) { context.Response.StatusCode = 409; return; }
        try
        {
            using var host = await context.WebSockets.AcceptWebSocketAsync();
            var other = await entry.Viewer.Task.WaitAsync(TimeSpan.FromMinutes(2),ct);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            async Task Copy(WebSocket from, WebSocket to)
            {
                var buffer = new byte[16384];
                try
                {
                    while (true)
                    {
                        var part = await from.ReceiveAsync(buffer.AsMemory(),stop.Token);
                        if (part.MessageType != WebSocketMessageType.Binary) return;
                        if (part.Count > 0)
                            await to.SendAsync(buffer.AsMemory(0,part.Count),WebSocketMessageType.Binary,true,stop.Token);
                    }
                }
                finally { stop.Cancel(); }
            }
            await Task.WhenAll(Copy(host,other),Copy(other,host));
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or TimeoutException or IOException) { }
        finally
        {
            Interlocked.CompareExchange(ref current,null,entry);
            entry.Done.TrySetResult();
        }
    }
}
