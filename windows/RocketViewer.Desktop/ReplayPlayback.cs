using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed class ReplayPlayback(ClientWebSocket socket)
{
    private TaskCompletionSource<string>? _pending;

    internal void Observe(JsonObject packet)
    {
        if (GameCapture.Str(packet, "Event") == "ReplayCreated")
            Volatile.Read(ref _pending)?.TrySetResult(GameCapture.Str(packet["Data"] as JsonObject, "FileName") ?? "");
    }

    internal void Disconnected() =>
        Volatile.Read(ref _pending)?.TrySetException(new WebSocketException(WebSocketError.ConnectionClosedPrematurely));

    internal static readonly string Demos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "My Games", "Rocket League", "TAGame", "Demos");

    internal async Task<string> Load(string path, CancellationToken token, int? startFrame = null)
    {
        var confirmation = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _pending, confirmation, null) != null)
            throw new InvalidOperationException("Eine Wiedergabe wird bereits geladen.");
        try
        {
            async Task Send(object data)
            {
                var message = JsonSerializer.SerializeToUtf8Bytes(new { Command = "LoadReplay", Data = data });
                await socket.SendAsync(message.AsMemory(), WebSocketMessageType.Text, true, token);
            }
            async Task<string> Confirm(int seconds)
            {
                var loaded = await confirmation.Task.WaitAsync(TimeSpan.FromSeconds(seconds), token);
                if (startFrame is int frame)
                {
                    var seek = JsonSerializer.SerializeToUtf8Bytes(new { Command = "SeekReplay", Data = new { Frame = frame } });
                    await socket.SendAsync(seek.AsMemory(), WebSocketMessageType.Text, true, token);
                }
                return loaded;
            }
            if (string.Equals(Path.GetDirectoryName(path), Demos, StringComparison.OrdinalIgnoreCase))
            {
                await Send(new { FileName = Path.GetFileNameWithoutExtension(path) });
                try { return await Confirm(5); }
                catch (TimeoutException) { /* Older clients may require the full path. */ }
            }
            await Send(new { Path = Path.GetFullPath(path).Replace('\\', '/') });
            return await Confirm(10);
        }
        finally { Interlocked.Exchange(ref _pending, null); }
    }

    internal static async Task<string> ConnectAndLoad(int port, string path, CancellationToken token, int? startFrame = null)
    {
        using var connection = new ClientWebSocket();
        await connection.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), token);
        var playback = new ReplayPlayback(connection);
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Listen()
        {
            try
            {
                while (await GameCapture.Receive(connection, reading.Token) is { } packet)
                    playback.Observe(packet);
            }
            finally { playback.Disconnected(); }
        }
        var result = playback.Load(path, token, startFrame);
        var listener = Listen();
        try
        {
            var name = await result;
            if (connection.State == WebSocketState.Open)
                await connection.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, token);
            return name;
        }
        finally
        {
            reading.Cancel();
            try { await listener; }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { }
        }
    }
}
