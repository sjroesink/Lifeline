using System.Globalization;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Life;

static class GarminTrial
{
    const string PersonalApi = "https://personal.connectapi.garmin.com";
    sealed record SavedDay(DateOnly Day, bool Excluded, double? Sleep, double? Score,
        double? Hrv, int HrvCount, double? Rest, int RestCount);

    internal static async Task<int> Run(string[] args, IServiceProvider services)
    {
        var oldest = args.Length == 4 && args[3] == "--oldest-activity";
        if ((args.Length != 3 && !oldest) || !ParseDate(args[1], out var from)
            || !ParseDate(args[2], out var to) || to.DayNumber - from.DayNumber is < 0 or > 30)
        {
            Console.Error.WriteLine("Usage: garmin-probe YYYY-MM-DD YYYY-MM-DD [--oldest-activity] (up to 31 days).");
            return 2;
        }
        try
        {
            var report = await Compare(from, to, oldest, services.GetRequiredService<NpgsqlDataSource>(),
                services.GetRequiredService<SourceReader>(), services.GetRequiredService<IHttpClientFactory>(),
                services.GetRequiredService<TimeZoneInfo>());
            Console.WriteLine(JsonSerializer.Serialize(report, Database.Json));
            return 0;
        }
        catch (SourceProblem problem)
        {
            Console.Error.WriteLine(problem.Message);
        }
        catch (Exception problem)
        {
            Console.Error.WriteLine($"Garmin trial failed ({problem.GetType().Name}). Check the local database, key directory and network.");
        }
        return 1;
    }

    static bool ParseDate(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    internal static async Task<object> Compare(DateOnly from, DateOnly to, bool oldest, NpgsqlDataSource db,
        SourceReader reader, IHttpClientFactory clients, TimeZoneInfo zone)
    {
        if (to.DayNumber - from.DayNumber is < 0 or > 30 ||
            to > DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone)))
            throw new SourceProblem("Choose up to 31 past or current local dates.");
        await using var connection = await db.OpenConnectionAsync();
        await using var snapshot = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
        await connection.ExecuteAsync("SET TRANSACTION READ ONLY", transaction: snapshot);
        var source = await connection.QuerySingleOrDefaultAsync<SourceRow>(
            """
            SELECT s.id,s.kind,@url AS BaseUrl,a.secret,s.entity,s.interval_minutes AS IntervalMinutes,s.failures,
                   NULL::text AS Attribute,NULL::text AS UnitAttribute,NULL::text AS FixedUnit
            FROM sources s CROSS JOIN garmin_account a WHERE s.kind='garmin' AND NOT s.paused
            """, new { url = PersonalApi }, snapshot)
            ?? throw new SourceProblem("Select the sleep and recovery dataset and connect a Garmin account first.");
        var days = (await connection.QueryAsync<SavedDay>(
            """
            SELECT d.day, x.day IS NOT NULL AS excluded,n.seconds::float8 AS sleep,n.score,
                p.hrv,p.hrv_count AS HrvCount,p.rest,p.rest_count AS RestCount
            FROM (SELECT @from::date+i AS day FROM generate_series(0,@to::date-@from::date) i) d
            LEFT JOIN excluded_days x ON x.source_id=@id AND x.day=d.day
            LEFT JOIN nights n ON n.source_id=@id AND n.day=d.day
            LEFT JOIN LATERAL (
                SELECT max(value) FILTER(WHERE dataset='hrv') AS hrv,count(*) FILTER(WHERE dataset='hrv')::int AS hrv_count,
                    max(value) FILTER(WHERE dataset='heart') AS rest,count(*) FILTER(WHERE dataset='heart')::int AS rest_count
                FROM points WHERE source_id=@id AND day=d.day AND value IS NOT NULL AND
                    ((metric='hrv.night' AND dataset='hrv' AND unit='ms') OR
                     (metric='heart.rest' AND dataset='heart' AND unit='bpm'))
            ) p ON true ORDER BY d.day
            """, new { source.Id, from, to }, snapshot)).ToArray();
        await snapshot.CommitAsync();
        var counts = new Dictionary<string, Dictionary<string, int>>();
        var firstGarminDay = new Dictionary<string, DateOnly>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var checkedDays = 0;
        foreach (var day in days.Where(d => !d.Excluded))
        {
            if (checkedDays > 0) await Task.Delay(TimeSpan.FromSeconds(2), timeout.Token);
            var fresh = await reader.Fetch(source, day.Day, timeout.Token);
            var night = fresh.Single(b => b.Dataset == "sleep").Night;
            void Count(string metric, double? saved, int savedCount, double? value)
            {
                var status = savedCount > 1 ? "ambiguousLocal" : (saved, value) switch {
                    (null, null) => "bothMissing", (null, _) => "localMissing", (_, null) => "garminMissing",
                    _ when saved == value => "match", _ => "different",
                };
                if (!counts.TryGetValue(metric, out var statuses)) counts[metric] = statuses = [];
                statuses[status] = statuses.GetValueOrDefault(status) + 1;
                if (value.HasValue) firstGarminDay.TryAdd(metric, day.Day);
            }
            Count("sleep", day.Sleep, 1, night?.Seconds);
            Count("score", day.Score, 1, night?.Score);
            Count("hrv", day.Hrv, day.HrvCount, fresh.Single(b => b.Dataset == "hrv").Points.SingleOrDefault(p => p.Metric == "hrv.night")?.Value);
            Count("rest", day.Rest, day.RestCount, fresh.Single(b => b.Dataset == "heart").Points.SingleOrDefault(p => p.Metric == "heart.rest")?.Value);
            checkedDays++;
        }
        DateOnly? earliestActivity = null;
        if (oldest)
        {
            using var client = clients.CreateClient("sources");
            var data = await reader.Garmin(client, PersonalApi, source.Secret,
                "/activitylist-service/activities/search/activities?start=0&limit=1&sortBy=startLocal&sortOrder=asc", timeout.Token);
            earliestActivity = FirstActivityDate(data);
            if (earliestActivity.HasValue && await connection.ExecuteScalarAsync<bool>(
                """
                SELECT EXISTS(SELECT FROM excluded_days x JOIN sources s ON s.id=x.source_id
                    WHERE x.day=@day AND (s.kind='garmin' OR (s.kind='garmin-extra' AND s.entity='activities')))
                """, new { day = earliestActivity }))
                earliestActivity = null;
        }
        return new { from, to, zone = zone.Id, checkedDays, excludedDays = days.Length - checkedDays,
            metrics = counts, firstGarminDay, firstActivityRequested = oldest, earliestActivity };
    }

    internal static DateOnly? FirstActivityDate(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Array)
        {
            if (data.GetArrayLength() == 0) return null;
            if (data.GetArrayLength() == 1 && data[0].String("startTimeLocal") is string local &&
                DateTime.TryParseExact(local, ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
                return DateOnly.FromDateTime(start);
        }
        throw new SourceProblem("The earliest activity response has no recognizable local start date.");
    }
}
