using System.Text.Json;

namespace Life;

static class GarminExtra
{
    internal const string VerifiedActivityWindow = "activities-list-v2";

    internal static readonly string[] Datasets =
    [
        "summary",
        "weight",
        "vo2",
        "activities",
        "battery",
        "spo2",
    ];

    internal static async Task<Batch> Read(
        string dataset,
        string date,
        DateTime midnight,
        Func<string, Task<JsonElement>> get
    )
    {
        if (dataset == "summary")
            return SourceReader.ParseSummary(
                await get("/usersummary-service/usersummary/daily?calendarDate=" + date),
                midnight
            );
        JsonElement data;
        if (dataset == "activities")
        {
            var list = new List<JsonElement>();
            const int size = 50;
            while (true)
            {
                var page = await get(
                    $"/activitylist-service/activities/search/activities?startDate={date}&endDate={date}&start={list.Count}&limit={size}"
                );
                if (page.ValueKind != JsonValueKind.Array)
                    throw new SourceProblem(
                        "The activity page is not a list. Check the source response."
                    );
                list.AddRange(page.EnumerateArray());
                if (page.GetArrayLength() < size)
                    break;
                if (list.Count >= 1000)
                    throw new SourceProblem(
                        "More than 1,000 activities in one day. Check pagination."
                    );
            }
            data = JsonSerializer.SerializeToElement(list);
        }
        else
            data = await get(
                dataset switch
                {
                    "weight" => $"/weight-service/weight/all/{date}/{date}",
                    "vo2" => $"/metrics-service/metrics/maxmet/daily/{date}/{date}",
                    "battery" =>
                        $"/wellness-service/wellness/bodyBattery/reports/daily?startDate={date}&endDate={date}",
                    "spo2" => $"/wellness-service/wellness/daily/spo2acclimation/{date}",
                    _ => throw new SourceProblem("Unknown Garmin dataset."),
                }
            );
        return Parse(dataset, data, midnight);
    }

    internal static Batch Parse(string dataset, JsonElement data, DateTime midnight)
    {
        var points = new List<Point>();
        var activityStarts = new HashSet<DateTime>();
        IEnumerable<JsonElement> rows =
            data.ValueKind == JsonValueKind.Array ? data.EnumerateArray() : [data];
        foreach (var row in rows)
        {
            switch (dataset)
            {
                case "weight":
                    if (
                        row.Instant("timestampGMT") is DateTime at
                        && row.Number("weight") is double kg
                        && kg > 0
                    )
                        points.Add(new("weight", at, kg, null, "kg"));
                    break;
                case "vo2":
                    foreach (var sport in new[] { "generic", "cycling", "rowing" })
                    {
                        var record = row.Child(sport);
                        if (
                            (record.Number("vo2MaxPreciseValue") ?? record.Number("vo2MaxValue"))
                                is double v
                            && v > 0
                        )
                            points.Add(new("vo2." + sport, midnight, v, null, "ml/kg/min"));
                    }
                    break;
                case "activities":
                    if (row.Instant("startTimeGMT") is not DateTime start)
                        throw new SourceProblem(
                            "An activity has no usable start time. Check the source response."
                        );
                    if (!activityStarts.Add(start))
                        throw new SourceProblem(
                            "Multiple activities share a start time. Check the source response."
                        );
                    points.Add(
                        new(
                            "activity",
                            start,
                            null,
                            row.String("activityName")
                                ?? row.Child("activityType").String("typeKey"),
                            ""
                        )
                    );
                    foreach (
                        var (key, unit) in new[]
                        {
                            ("duration", "s"),
                            ("distance", "m"),
                            ("activityTrainingLoad", "score"),
                        }
                    )
                        if (row.Number(key) is double amount)
                            points.Add(new("activity." + key, start, amount, null, unit));
                    break;
                case "battery":
                    ReadArray(
                        row,
                        "bodyBatteryValuesArray",
                        "bodyBatteryValueDescriptorDTOList",
                        "bodyBatteryValueDescriptor",
                        "bodyBatteryLevel",
                        "bodyBattery",
                        "score",
                        points
                    );
                    break;
                case "spo2":
                    if (row.Number("avgSleepSpO2") is double avg && avg > 0)
                        points.Add(new("spo2.sleep", midnight, avg, null, "%"));
                    ReadArray(
                        row,
                        "spO2SingleValues",
                        "spO2SingleValuesDescriptorList",
                        "spo2ValueDesc",
                        "spo2Level",
                        "spo2",
                        "%",
                        points
                    );
                    break;
            }
        }
        return new(dataset, data, points);
    }

    static void ReadArray(
        JsonElement row,
        string valuesKey,
        string descriptorsKey,
        string prefix,
        string valueKey,
        string metric,
        string unit,
        List<Point> points
    )
    {
        var descriptors = row.Child(descriptorsKey);
        var values = row.Child(valuesKey);
        if (descriptors.ValueKind != JsonValueKind.Array || values.ValueKind != JsonValueKind.Array)
            return;
        var indexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in descriptors.EnumerateArray())
            if (
                d.String(prefix + "Key") is string key
                && d.Number(prefix + "Index") is double index
                && index >= 0
            )
                indexes[key] = (int)index;
        if (
            !indexes.TryGetValue("timestamp", out var time)
            || !indexes.TryGetValue(valueKey, out var value)
        )
            return;
        foreach (var v in values.EnumerateArray())
            if (
                v.ValueKind == JsonValueKind.Array
                && v.GetArrayLength() > Math.Max(time, value)
                && v[time].ValueKind == JsonValueKind.Number
                && v[time].TryGetInt64(out var ms)
                && v[value].ValueKind == JsonValueKind.Number
                && v[value].TryGetDouble(out var level)
                && level >= 0
            )
                points.Add(
                    new(
                        metric,
                        DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime,
                        level,
                        null,
                        unit
                    )
                );
    }
}
