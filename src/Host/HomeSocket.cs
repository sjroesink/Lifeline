using System.Net.WebSockets;
using System.Text.Json;

namespace Life;

sealed class HomeSocket : IDisposable
{
    readonly ClientWebSocket socket = new();

    public void Dispose() => socket.Dispose();

    internal static async Task<HomeSocket> Connect(string url, string key, CancellationToken cancel)
    {
        var channel = new HomeSocket();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            var ct = timeout.Token;
            var uri = new UriBuilder(url.TrimEnd('/') + "/api/websocket");
            uri.Scheme = uri.Scheme == "https" ? "wss" : "ws";
            channel.socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
            channel.socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);
            await channel.socket.ConnectAsync(uri.Uri, ct);
            if ((await channel.Receive(ct)).String("type") != "auth_required")
                throw new SourceProblem("Unknown Home Assistant authentication protocol.");
            await channel.Send(new { type = "auth", access_token = key }, ct);
            if ((await channel.Receive(ct)).String("type") != "auth_ok")
                throw new SourceProblem("Home Assistant rejected the credential.", true);
            return channel;
        }
        catch
        {
            channel.Dispose();
            throw;
        }
    }

    internal async Task Send(object message, CancellationToken ct) =>
        await socket.SendAsync(
            JsonSerializer.SerializeToUtf8Bytes(message).AsMemory(),
            WebSocketMessageType.Text,
            true,
            ct
        );

    internal async Task<JsonElement> Receive(CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var block = new byte[8192];
        while (true)
        {
            var message = await socket.ReceiveAsync(block.AsMemory(), ct);
            if (message.MessageType != WebSocketMessageType.Text)
                throw new SourceProblem("Home Assistant closed the connection.");
            if (buffer.Length + message.Count > 2_000_000)
                throw new SourceProblem("Home Assistant response exceeds the size limit.");
            buffer.Write(block, 0, message.Count);
            if (message.EndOfMessage)
                break;
        }
        return JsonSerializer.Deserialize<JsonElement>(
            buffer.GetBuffer().AsSpan(0, (int)buffer.Length)
        );
    }
}
