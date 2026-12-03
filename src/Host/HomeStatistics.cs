using System.Text.Json;

namespace Life;

static class HomeStatistics
{
    sealed record Units(string? Display, string? Stored, string? Class);

    static readonly string[] Aggregates = ["mean", "min", "max", "sum"];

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
        var id = 0;
        var ids = new[] { source.Entity };
        async Task<JsonElement> Request(Dictionary<string, object> command)
        {
            command["id"] = ++id;
            command["statistic_ids"] = ids;
            await socket.Send(command, ct);
            var result = await socket.Receive(ct);
            if (result.String("type") != "result" || result.Number("id") != id)
                throw new SourceProblem("Unexpected Recorder reply.");
            return result;
        }
        async Task<Units?> Metadata()
        {
            var result = await Request(new() { ["type"] = "recorder/get_statistics_metadata" });
            if (result.Child("error").String("code") is "unknown_command" or "unauthorized")
                return null;
            if (
                result.Child("success").ValueKind != JsonValueKind.True
                || result.Child("result").ValueKind != JsonValueKind.Array
            )
                throw new SourceProblem("Recorder could not retrieve statistic metadata.");
            foreach (var item in result.Child("result").EnumerateArray())
                if (item.String("statistic_id") == source.Entity)
                    return new(
                        item.String("display_unit_of_measurement"),
                        item.String("statistics_unit_of_measurement"),
                        item.String("unit_class")
                    );
            return null;
        }
        var units = await Metadata();
        var query = new Dictionary<string, object>
        {
            ["type"] = "recorder/statistics_during_period",
            ["start_time"] = start.ToString("O"),
            ["end_time"] = end.ToString("O"),
            ["period"] = "hour",
            ["types"] = Aggregates,
        };
        if (units is { Class.Length: > 0, Display.Length: > 0 })
            query["units"] = new Dictionary<string, string> { [units.Class] = units.Display };
        var reply = await Request(query);
        if (reply.Child("error").String("code") == "invalid_format" && query.Remove("units"))
            reply = await Request(query);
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
        var result = reply.Child("result");
        var rows = result.Child(source.Entity);
        if (
            result.ValueKind != JsonValueKind.Object
            || rows.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Array)
        )
            throw new SourceProblem("Recorder returned an unknown hourly format.");
        if (rows.ValueKind == JsonValueKind.Undefined)
            rows = JsonSerializer.SerializeToElement(Array.Empty<object>());
        var unit = units?.Display ?? "";
        // Without an explicit conversion, Recorder returns values in its current display unit.
        if (
            rows.GetArrayLength() > 0
            && unit.Length > 0
            && !query.ContainsKey("units")
            && await Metadata() != units
        )
            unit = "";
        var points = new List<Point>();
        var selectedRows = new List<JsonElement>();
        foreach (var row in rows.EnumerateArray())
        {
            var at = row.Instant("start")
                ?? throw new SourceProblem("Recorder returned an invalid hourly timestamp.");
            if (at < start || at > end.AddHours(-1))
                continue;
            selectedRows.Add(row);
            foreach (var name in Aggregates)
                if (row.Number(name) is double value)
                    points.Add(new("environment.hour." + name, at, value, null, unit));
        }
        return new(
            "hourly",
            JsonSerializer.SerializeToElement(
                new
                {
                    statisticId = source.Entity,
                    units,
                    requestedUnit = query.ContainsKey("units") ? units?.Display : null,
                    unit,
                    rows = selectedRows,
                },
                Database.Json
            ),
            points
        );
    }
}
