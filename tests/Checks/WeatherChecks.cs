using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

static class WeatherChecks
{
    internal static async Task Run(NpgsqlConnection sql, NpgsqlDataSource db, IDataProtectionProvider keys, TimeZoneInfo zone)
    {
        var fixture = new Fixture();
        using var client = fixture.CreateClient("sources");
        var source = new SourceRow(Guid.NewGuid(), "weather", "https://fixture.invalid", "", "52.1,5.1", 60, 0);
        var autumn = new DateOnly(2026, 10, 25);
        var spring = new DateOnly(2026, 3, 29);
        var weather = await Weather.Read(source, autumn, client, zone, default);
        var temperatures = weather.Points.Where(p => p.Metric == "temperature_2m").ToArray();
        var autumnStart = new DateTime(2026, 10, 24, 22, 0, 0, DateTimeKind.Utc);
        var springStart = new DateTime(2026, 3, 28, 23, 0, 0, DateTimeKind.Utc);
        Check(temperatures.Select(p => p.At).SequenceEqual(Enumerable.Range(0, 25).Select(i => autumnStart.AddHours(i)))
            && temperatures.Count(p => TimeZoneInfo.ConvertTimeFromUtc(p.At, zone).Hour == 2) == 2
            && weather.Points.Any(p => p.Metric == "sunshine_duration" && p.Value == 0)
            && !Weather.ArchiveIncomplete(weather), "Both hours of the repeated autumn clock and actual zero sunshine must survive import.");
        var air = await Weather.Read(source with { Kind = "air" }, spring, client, zone, default);
        Check(air.Points.Where(p => p.Metric == "pm2_5").Select(p => p.At)
                .SequenceEqual(Enumerable.Range(0, 23).Select(i => springStart.AddHours(i)))
            && air.Points.Count(p => p.Metric == "alder_pollen") == 23
            && air.Points.All(p => p.Metric != "olive_pollen")
            && air.Raw.GetProperty("payload").GetProperty("hourly").GetProperty("time").GetArrayLength() == 23,
            "The spring air-quality day must retain exactly 23 hours and leave unavailable pollen unfilled.");
        var date = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);
        Check(Weather.ArchiveEligibleThrough(date, zone) == new DateOnly(2026, 12, 2)
            && Weather.ArchiveEligibleThrough(date, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")) == new DateOnly(2026, 12, 1),
            "Archive eligibility must account for the last UTC date needed by the local day.");
        fixture.Misaligned = true;
        try
        {
            await Weather.Read(source, autumn, client, zone, default);
            throw new Exception("A truncated metric array must reject the entire response.");
        }
        catch (SourceProblem) { }
        fixture.Misaligned = false;

        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, zone));
        var eligible = Weather.ArchiveEligibleThrough(now, zone);
        var id = source.Id;
        fixture.UnpublishedStart = Database.Midnight(eligible, zone);
        await sql.ExecuteAsync("""
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day)
                VALUES(@id,'weather','Archive fixture','','','52.1,5.1',60,@eligible::date-1,@today::date+1);
            INSERT INTO sync_jobs(source_id,day) VALUES(@id,@eligible::date-1),(@id,@eligible),(@id,@today);
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
                VALUES(@id,'weather-era5',@eligible::date-1,'temperature_2m',@wrongHour,100,'°C');
            """, new { id, eligible, today, wrongHour = fixture.UnpublishedStart });
        var worker = new SyncWorker(db, new SourceReader(fixture, keys, zone), zone, NullLogger<SyncWorker>.Instance);
        var requestsBeforeSync = fixture.Requests;
        Check(await worker.RunOne(default) && await worker.RunOne(default) && !await worker.RunOne(default)
            && fixture.Requests == requestsBeforeSync + 2, "Only eligible days may call ERA5, and waiting for the newest day must not block older imports.");
        Check(await sql.ExecuteScalarAsync<bool>("""
            SELECT s.failures=0 AND s.last_error IS NULL
                AND EXISTS(SELECT FROM sync_jobs WHERE source_id=@id AND day=@eligible AND due_at>now() AND last_error IS NULL)
                AND NOT EXISTS(SELECT FROM source_windows WHERE source_id=@id AND day>=@eligible)
                AND NOT EXISTS(SELECT FROM raw_records WHERE source_id=@id AND day>=@eligible)
                AND EXISTS(SELECT FROM source_windows WHERE source_id=@id AND day=@eligible::date-1 AND record_count>0)
                AND NOT EXISTS(SELECT FROM points WHERE source_id=@id AND day=@eligible::date-1 AND observed_at>=@wrongHour)
            FROM sources s WHERE id=@id
            """, new { id, eligible, wrongHour = fixture.UnpublishedStart }),
            "An incomplete recent archive must retry without a false window, and a successful reimport must replace the old daily bucket.");
        await sql.ExecuteAsync("DELETE FROM sources WHERE id=@id", new { id });
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    sealed class Fixture : HttpMessageHandler, IHttpClientFactory
    {
        internal bool Misaligned { get; set; }
        internal DateTime? UnpublishedStart { get; set; }
        internal int Requests { get; private set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            var uri = request.RequestUri!;
            var air = uri.Host == "air-quality-api.open-meteo.com" && uri.AbsolutePath == "/v1/air-quality";
            var query = uri.Query[1..].Split('&').Select(value => value.Split('=', 2))
                .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
            Check(query["timeformat"] == "unixtime" && query["timezone"] == "GMT"
                && (air || (uri.Host == "archive-api.open-meteo.com" && uri.AbsolutePath == "/v1/archive" && query["models"] == "era5")),
                "Weather queries must use the fixed Open-Meteo hosts and explicit UTC time limits.");
            DateTime Hour(string key) => DateTime.ParseExact(query[key], "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            var start = Hour("start_hour");
            var hours = (int)(Hour("end_hour") - start).TotalHours + 1;
            var timestamps = Enumerable.Range(0, hours).Select(i => new DateTimeOffset(start.AddHours(i)).ToUnixTimeSeconds());
            var hourly = new Dictionary<string, object> { ["time"] = timestamps };
            var units = new Dictionary<string, string>();
            foreach (var metric in query["hourly"].Split(','))
            {
                var length = Misaligned && metric == "surface_pressure" ? hours - 1 : hours;
                hourly[metric] = Enumerable.Range(0, length).Select(i => metric switch
                {
                    "olive_pollen" => (double?)null,
                    "temperature_2m" when start == UnpublishedStart && i >= hours / 2 => null,
                    "sunshine_duration" => 0,
                    _ => 18,
                });
                units[metric] = metric == "temperature_2m" ? "°C" : "fixture";
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { hourly, hourly_units = units }),
            });
        }
    }
}
