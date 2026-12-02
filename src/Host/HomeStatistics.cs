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
        using var socket = await HomeSocket.Connect(source.BaseUrl, key, ct);
        await socket.Send(
            new
            {
                id = 1,
                type = "recorder/statistics_during_period",
                start_time = start.ToString("O"),
                end_time = end.ToString("O"),
                statistic_ids = new[] { source.Entity },
                period = "hour",
                types = new[] { "mean", "min", "max", "sum" },
            },
            ct
        );
        var reply = await socket.Receive(ct);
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
