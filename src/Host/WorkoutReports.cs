using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;

namespace Life;

static class WorkoutReports
{
    const string Method = "recorded-workouts-v1";
    internal const string ToolName = "get_workouts";
    const int MaxDays = 366;
    const int MaxSessions = 500;

    record Candidate(Guid SourceId, string Kind, DateOnly Day, DateTime ObservedAt, string? Sport,
        double? DurationSeconds, double? DistanceMeters);
    record ActivityPayload(Guid SourceId, DateOnly Day, string Payload);
    record Preview(string Tool, string Selection, WorkoutReport Result);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal record WorkoutSession(DateOnly Day, string Sport, double? DistanceMeters, double? DurationSeconds);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal record WorkoutTotals(int Count, int WithDistance, int WithDuration, double? DistanceMeters,
        double? DurationSeconds, double? LongestMeters);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal record WorkoutWeek(DateOnly From, DateOnly To, int VerifiedDays, WorkoutTotals Totals);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal record WorkoutReport(string Method, string Sport, DateOnly From, DateOnly To, string Zone, int VerifiedDays,
        int UnknownSport, int Conflicts, WorkoutTotals Totals, WorkoutWeek[] Weeks, WorkoutSession[] Sessions);

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/analyses/workouts", async (DateOnly from, DateOnly to, string sport,
            NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
            TypedResults.Ok(await Read(db, zone, from, to, sport, ct))).Produces(400);
        api.MapGet("/analyses/workouts.csv", async (DateOnly from, DateOnly to, string sport,
            NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
        {
            var report = await Read(db, zone, from, to, sport, ct);
            var csv = new StringBuilder("date,sport,distance_meters,duration_seconds\r\n");
            foreach (var row in report.Sessions)
                csv.Append(CultureInfo.InvariantCulture, $"{row.Day:yyyy-MM-dd},{row.Sport},{row.DistanceMeters:R},{row.DurationSeconds:R}\r\n");
            var filename = FormattableString.Invariant($"lifeline-workouts-{sport}-{from:yyyy-MM-dd}-{to:yyyy-MM-dd}.csv");
            return Results.File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", filename);
        }).WithBinaryDownload("text/csv").Produces(400);
    }

    static async Task<WorkoutReport> Read(NpgsqlDataSource db, TimeZoneInfo zone,
        DateOnly from, DateOnly to, string sport, CancellationToken ct)
    {
        if (!ValidRange(from, to) || !ValidFilter(sport))
            throw new ArgumentException("Select a supported sport and a period of up to 366 days.");
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        using var rows = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT s.id AS SourceId,s.kind,p.day,p.observed_at AS ObservedAt,
                max(p.state) FILTER (WHERE p.metric='activity') AS Sport,
                max(p.value) FILTER (WHERE p.metric='activity.duration' AND p.unit='s') AS DurationSeconds,
                max(p.value) FILTER (WHERE p.metric='activity.distance' AND p.unit='m') AS DistanceMeters
            FROM sources s JOIN points p ON p.source_id=s.id
            WHERE ((s.kind='garmin-extra' AND s.entity='activities' AND p.dataset='activities')
                OR (s.kind='garmin-file' AND p.dataset='fit-v1'))
                AND p.observed_at>=@start AND p.observed_at<@stop AND p.metric IN ('activity','activity.duration','activity.distance')
                AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND x.day=p.day)
            GROUP BY s.id,s.kind,p.day,p.observed_at
            ORDER BY p.observed_at,s.id,p.day;
            SELECT DISTINCT ON (r.source_id,r.day) r.source_id AS SourceId,r.day,r.payload::text
            FROM raw_records r JOIN sources s ON s.id=r.source_id
            WHERE s.kind='garmin-extra' AND s.entity='activities' AND r.dataset='activities'
                AND r.day BETWEEN @from::date-2 AND @to::date+2
                AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=r.source_id AND x.day=r.day)
            ORDER BY r.source_id,r.day,r.received_at DESC,r.hash DESC;
            SELECT DISTINCT w.day::timestamp FROM source_windows w JOIN sources s ON s.id=w.source_id
            WHERE s.kind='garmin-extra' AND s.entity='activities' AND w.dataset=@verified
                AND w.day BETWEEN @from AND @to
                AND w.received_at>=((w.day+1)::timestamp AT TIME ZONE @zone)
                AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=w.source_id AND x.day=w.day);
            """, new
        {
            from, to, zone = zone.Id, verified = GarminExtra.VerifiedActivityWindow,
            start = Database.Midnight(from, zone), stop = Database.Midnight(to.AddDays(1), zone),
        }, tx, cancellationToken: ct));
        var candidates = await rows.ReadAsync<Candidate>();
        var types = ReadTypes(await rows.ReadAsync<ActivityPayload>());
        var verifiedDays = (await rows.ReadAsync<DateTime>()).Select(DateOnly.FromDateTime).ToHashSet();
        await tx.CommitAsync(ct);

        var sessions = new List<WorkoutSession>();
        var conflicts = 0;
        var unknown = 0;
        foreach (var group in candidates.GroupBy(row => row.ObservedAt))
        {
            var identified = group.Select(row => (Row: row, Sport: row.Kind == "garmin-file"
                ? Classify(row.Sport) : types.GetValueOrDefault((row.SourceId, row.Day, row.ObservedAt)) ?? "unknown")).ToArray();
            var (activity, category) = identified[0];
            if (identified.Length > 1)
            {
                if (identified.Length != 2 || !Matches(identified[0].Row, identified[1].Row)
                    || (identified[0].Sport != "unknown" && identified[1].Sport != "unknown"
                        && identified[0].Sport != identified[1].Sport))
                {
                    if (sport == "all" || identified.Any(item => item.Sport == sport || item.Sport == "unknown"))
                        conflicts++;
                    continue;
                }
                var api = identified.Single(item => item.Row.Kind == "garmin-extra");
                var file = identified.Single(item => item.Row.Kind == "garmin-file");
                activity = api.Row;
                category = api.Sport == "unknown" ? file.Sport : api.Sport;
            }
            if (category == "unknown")
                unknown++;
            if (sport != "all" && sport != category)
                continue;
            sessions.Add(new WorkoutSession(DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(activity.ObservedAt, zone)),
                category, ValidNumber(activity.DistanceMeters, true), ValidNumber(activity.DurationSeconds, false)));
            if (sessions.Count > MaxSessions)
                throw new ArgumentException("Select a shorter period to include at most 500 workouts.");
        }

        var weeks = new List<WorkoutWeek>();
        for (var start = from; start <= to;)
        {
            var end = WeekEnd(start, to);
            weeks.Add(new WorkoutWeek(start, end, verifiedDays.Count(day => day >= start && day <= end),
                Summarize(sessions.Where(row => row.Day >= start && row.Day <= end))));
            start = end.AddDays(1);
        }
        return new WorkoutReport(Method, sport, from, to, zone.Id, verifiedDays.Count, unknown, conflicts,
            Summarize(sessions), [.. weeks], [.. sessions]);
    }

    static Dictionary<(Guid SourceId, DateOnly Day, DateTime Start), string> ReadTypes(IEnumerable<ActivityPayload> payloads)
    {
        var result = new Dictionary<(Guid, DateOnly, DateTime), string>();
        foreach (var row in payloads)
        {
            using var json = JsonDocument.Parse(row.Payload);
            var payload = json.RootElement;
            IEnumerable<JsonElement> activities = payload.ValueKind == JsonValueKind.Array ? payload.EnumerateArray() : [payload];
            foreach (var activity in activities)
                if (activity.Instant("startTimeGMT") is DateTime start)
                    result[(row.SourceId, row.Day, start)] = Classify(activity.Child("activityType").String("typeKey"));
        }
        return result;
    }

    static string Classify(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        null or "" or "uncategorized" or "generic" => "unknown",
        "running" or "trail_running" or "treadmill_running" or "track_running" or "indoor_running"
            or "virtual_running" or "ultra_run" or "ultra_running" or "obstacle_run" => "running",
        "cycling" or "road_biking" or "mountain_biking" or "indoor_cycling" or "virtual_ride"
            or "gravel_cycling" or "cyclocross" or "bmx" => "cycling",
        "walking" or "casual_walking" or "speed_walking" or "indoor_walking" => "walking",
        "swimming" or "lap_swimming" or "open_water_swimming" => "swimming",
        _ => "other",
    };

    static bool Matches(Candidate a, Candidate b) => a.Kind != b.Kind
        && Math.Abs(a.DurationSeconds.GetValueOrDefault(double.NaN) - b.DurationSeconds.GetValueOrDefault(double.NaN)) <= 1
        && Math.Abs(a.DistanceMeters.GetValueOrDefault(double.NaN) - b.DistanceMeters.GetValueOrDefault(double.NaN)) <= 1;

    static double? ValidNumber(double? value, bool allowZero) =>
        value is double n && double.IsFinite(n) && (n > 0 || (allowZero && n == 0)) ? n : null;

    static WorkoutTotals Summarize(IEnumerable<WorkoutSession> sessions)
    {
        var rows = sessions.ToArray();
        var distances = rows.Select(row => row.DistanceMeters).OfType<double>().ToArray();
        var durations = rows.Select(row => row.DurationSeconds).OfType<double>().ToArray();
        return new WorkoutTotals(rows.Length, distances.Length, durations.Length,
            distances.Length > 0 ? ValidNumber(distances.Sum(), true) : null,
            durations.Length > 0 ? ValidNumber(durations.Sum(), false) : null,
            distances.Length > 0 ? distances.Max() : null);
    }

    static bool ValidRange(DateOnly from, DateOnly to) => from.DayNumber >= 2 && to.DayNumber <= DateOnly.MaxValue.DayNumber - 2
        && to.DayNumber - from.DayNumber is >= 0 and < MaxDays;
    static bool ValidSport(string sport) => sport is "running" or "cycling" or "walking" or "swimming" or "other" or "unknown";
    static bool ValidFilter(string sport) => sport == "all" || ValidSport(sport);
    static DateOnly WeekEnd(DateOnly start, DateOnly to) =>
        start.AddDays(Math.Min((7 - (int)start.DayOfWeek) % 7, to.DayNumber - start.DayNumber));

    internal static bool ValidateShare(JsonElement input)
    {
        if (ReportSharePolicy.Read<Preview>(input) is not { Tool: ToolName, Selection: "workouts", Result: { } report }
            || report is not { Method: Method, Zone.Length: > 0 and <= 100, Weeks: { }, Sessions: { Length: > 0 and <= MaxSessions } sessions }
            || !TimeZoneInfo.TryFindSystemTimeZoneById(report.Zone, out _)
            || !ValidRange(report.From, report.To) || !ValidFilter(report.Sport) || report.UnknownSport < 0 || report.Conflicts < 0
            || sessions.Any(row => row == null || row.Day < report.From || row.Day > report.To || !ValidSport(row.Sport)
                || (report.Sport != "all" && row.Sport != report.Sport)
                || ValidNumber(row.DistanceMeters, true) != row.DistanceMeters || ValidNumber(row.DurationSeconds, false) != row.DurationSeconds)
            || (report.Sport == "all" && report.UnknownSport != sessions.Count(row => row.Sport == "unknown"))
            || report.Totals != Summarize(sessions))
            return false;
        var day = report.From;
        var coverage = 0;
        foreach (var week in report.Weeks)
        {
            var end = WeekEnd(day, report.To);
            if (week == null || day > report.To || week.From != day || week.To != end
                || week.VerifiedDays < 0 || week.VerifiedDays > end.DayNumber - day.DayNumber + 1
                || week.Totals != Summarize(sessions.Where(row => row.Day >= week.From && row.Day <= week.To)))
                return false;
            coverage += week.VerifiedDays;
            day = end.AddDays(1);
        }
        return day == report.To.AddDays(1) && coverage == report.VerifiedDays;
    }
}
