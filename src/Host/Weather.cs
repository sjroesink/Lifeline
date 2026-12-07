using System.Globalization;
using System.Text.Json;

namespace Life;

static class Weather
{
    const string Temperature = "temperature_2m";

    internal static DateOnly ArchiveEligibleThrough(DateTime now, TimeZoneInfo zone)
    {
        // A local day is eligible only when all of its UTC dates reach the five-day archive lag.
        var archiveEnd = now.Date.AddDays(-4);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(archiveEnd, zone)).AddDays(-1);
    }

    internal static bool ArchiveIncomplete(Batch batch) =>
        batch.Points.Count(point => point.Metric == Temperature)
            != batch.Raw.GetProperty("payload").GetProperty("hourly").GetProperty("time").GetArrayLength();

    internal static DateOnly ArchiveGraceStart(DateOnly eligibleThrough) => eligibleThrough.AddDays(-2);

    internal static string Location(string input)
    {
        var parts = input.Split(',');
        if (
            parts.Length != 2
            || !double.TryParse(
                parts[0],
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var lat
            )
            || !double.TryParse(
                parts[1],
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var lon
            )
            || !double.IsFinite(lat)
            || !double.IsFinite(lon)
            || Math.Abs(lat) > 90
            || Math.Abs(lon) > 180
        )
            throw new ArgumentException(
                "Enter latitude and longitude separated by a comma, using decimal points."
            );
        return FormattableString.Invariant($"{lat:F1},{lon:F1}");
    }

    internal static async Task<Batch> Read(
        SourceRow source,
        DateOnly day,
        HttpClient client,
        TimeZoneInfo zone,
        CancellationToken ct
    )
    {
        var air = source.Kind == "air";
        string[] variables = air
            ? ["pm2_5", "pm10", "uv_index", "grass_pollen", "birch_pollen", "alder_pollen", "mugwort_pollen", "olive_pollen", "ragweed_pollen"]
            : [Temperature, "surface_pressure", "sunshine_duration"];
        var start = Database.Midnight(day, zone);
        var end = Database.Midnight(day.AddDays(1), zone);
        var firstHour = start.Date.AddHours(Math.Ceiling(start.TimeOfDay.TotalHours));
        var lastHour = end.Date.AddHours(Math.Ceiling(end.TimeOfDay.TotalHours) - 1);
        var expectedHours = (int)(lastHour - firstHour).TotalHours + 1;
        var loc = Location(source.Entity).Split(',');
        var url =
            (
                air
                    ? "https://air-quality-api.open-meteo.com/v1/air-quality"
                    : "https://archive-api.open-meteo.com/v1/archive"
            )
            + "?latitude="
            + loc[0]
            + "&longitude="
            + loc[1]
            + "&start_date="
            + firstHour.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            + "&end_date="
            + lastHour.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            + "&start_hour="
            + firstHour.ToString("yyyy-MM-dd'T'HH'%3A00'", CultureInfo.InvariantCulture)
            + "&end_hour="
            + lastHour.ToString("yyyy-MM-dd'T'HH'%3A00'", CultureInfo.InvariantCulture)
            + "&hourly="
            + string.Join(',', variables)
            + "&timeformat=unixtime&timezone=GMT"
            + (air ? "" : "&models=era5");
        using var resp = await client.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode)
            throw new SourceProblem(
                "Open-Meteo returned HTTP " + (int)resp.StatusCode,
                false,
                resp.Headers.RetryAfter?.Delta ?? (resp.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow),
                resp.StatusCode
            );
        var data = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
        var hours = data.Child("hourly");
        var units = data.Child("hourly_units");
        var times = hours.Child("time");
        var points = new List<Point>();
        if (times.ValueKind != JsonValueKind.Array || times.GetArrayLength() != expectedHours)
            throw new SourceProblem("Open-Meteo returned a different hourly window than requested.");
        var firstSecond = new DateTimeOffset(firstHour).ToUnixTimeSeconds();
        for (var i = 0; i < expectedHours; i++)
            if (times[i].ValueKind != JsonValueKind.Number || !times[i].TryGetInt64(out var at) || at != firstSecond + i * 3600)
                throw new SourceProblem("Open-Meteo returned unexpected hourly timestamps.");
        foreach (var metric in variables)
        {
            var values = hours.Child(metric);
            if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() != expectedHours)
                throw new SourceProblem("Open-Meteo returned a misaligned hourly metric.");
            var unit = units.String(metric) ?? "";
            for (var i = 0; i < expectedHours; i++)
            {
                if (values[i].ValueKind == JsonValueKind.Null)
                    continue;
                if (values[i].ValueKind != JsonValueKind.Number || !values[i].TryGetDouble(out var value) || !double.IsFinite(value))
                    throw new SourceProblem("Open-Meteo returned an invalid hourly value.");
                points.Add(new(metric, firstHour.AddHours(i), value, null, unit));
            }
        }
        // Keep model selection and returned grid coordinates alongside the provider response.
        return new(
            air ? "air-hourly" : "weather-era5",
            JsonSerializer.SerializeToElement(new { request = url, payload = data }),
            points
        );
    }
}
