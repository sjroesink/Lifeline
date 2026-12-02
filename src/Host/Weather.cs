using System.Globalization;
using System.Text.Json;

namespace Life;

static class Weather
{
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
        var variables = air
            ? "pm2_5,pm10,uv_index,grass_pollen,birch_pollen"
            : "temperature_2m,surface_pressure,sunshine_duration";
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
            + day.ToString("yyyy-MM-dd")
            + "&end_date="
            + day.ToString("yyyy-MM-dd")
            + "&hourly="
            + variables
            + "&timeformat=unixtime&timezone="
            + Uri.EscapeDataString(zone.Id)
            + (air ? "" : "&models=era5");
        using var resp = await client.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode)
            throw new SourceProblem(
                "Open-Meteo returned HTTP " + (int)resp.StatusCode,
                false,
                resp.Headers.RetryAfter?.Delta
            );
        var data = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);
        var hours = data.Child("hourly");
        var units = data.Child("hourly_units");
        var times = hours.Child("time");
        var points = new List<Point>();
        if (times.ValueKind != JsonValueKind.Array)
            throw new SourceProblem("Open-Meteo returned an unknown hourly format.");
        foreach (var metric in variables.Split(','))
        {
            var values = hours.Child(metric);
            if (values.ValueKind != JsonValueKind.Array)
                continue;
            for (int i = 0; i < Math.Min(times.GetArrayLength(), values.GetArrayLength()); i++)
            {
                if (values[i].ValueKind != JsonValueKind.Number)
                    continue;
                points.Add(
                    new(
                        metric,
                        DateTimeOffset.FromUnixTimeSeconds(times[i].GetInt64()).UtcDateTime,
                        values[i].GetDouble(),
                        null,
                        units.String(metric) ?? ""
                    )
                );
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
