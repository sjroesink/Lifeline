using System.Net.WebSockets;
using System.Text.Json;

namespace Life;

static class HomeStatistics
{
    internal static async Task<Batch> Read(
        SourceRow source,
        string key,
        DateTime start,
        DateTime end,
        CancellationToken cancel
    )
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        var ct = limit.Token;
        var uri = new UriBuilder(source.BaseUrl.TrimEnd('/') + "/api/websocket");
        uri.Scheme = uri.Scheme == "https" ? "wss" : "ws";
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(uri.Uri, ct);
        async Task<JsonElement> Receive()
        {
            using var stream = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var msg = await socket.ReceiveAsync(buffer.AsMemory(), ct);
                if (msg.MessageType != WebSocketMessageType.Text)
                    throw new SourceProblem("Recorder closed the connection.");
                stream.Write(buffer, 0, msg.Count);
                if (stream.Length > 2_000_000)
                    throw new SourceProblem("Recorder response exceeded the size limit.");
                if (msg.EndOfMessage)
                    break;
            }
            return JsonSerializer.Deserialize<JsonElement>(stream.ToArray());
        }
        async Task<JsonElement> Send(object message)
        {
            await socket.SendAsync(
                JsonSerializer.SerializeToUtf8Bytes(message).AsMemory(),
                WebSocketMessageType.Text,
                true,
                ct
            );
            return await Receive();
        }
        if ((await Receive()).String("type") != "auth_required")
            throw new SourceProblem("Unknown Home Assistant authentication protocol.");
        if ((await Send(new { type = "auth", access_token = key })).String("type") != "auth_ok")
            throw new SourceProblem("Recorder rejected the credential.", true);
        var reply = await Send(
            new
            {
                id = 1,
                type = "recorder/statistics_during_period",
                start_time = start.ToString("O"),
                end_time = end.ToString("O"),
                statistic_ids = new[] { source.Entity },
                period = "hour",
                types = new[] { "mean", "min", "max", "sum" },
            }
        );
        if (reply.Child("success").ValueKind != JsonValueKind.True)
        {
            if (reply.Child("error").String("code") == "unknown_command")
                return new(
                    "hourly-unsupported",
                    JsonSerializer.SerializeToElement(Array.Empty<object>()),
                    []
                );
            throw new SourceProblem("Recorder could not retrieve hourly statistics.");
        }
        var rows = reply.Child("result").Child(source.Entity);
        var points = new List<Point>();
        if (rows.ValueKind == JsonValueKind.Array)
            foreach (var row in rows.EnumerateArray())
            {
                var at = row.Instant("start");
                if (at is null || at < start || at >= end)
                    continue;
                foreach (var name in new[] { "mean", "min", "max", "sum" })
                    if (row.Number(name) is double value)
                        points.Add(new("environment.hour." + name, at.Value, value, null, ""));
            }
        return new(
            "hourly",
            rows.ValueKind == JsonValueKind.Array
                ? rows
                : JsonSerializer.SerializeToElement(Array.Empty<object>()),
            points
        );
    }
}
