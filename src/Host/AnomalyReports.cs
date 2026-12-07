using static Life.RecoveryBaseline;
using System.Data;
using Dapper;
using Npgsql;

namespace Life;

static class AnomalyReports
{

    internal const double Threshold = 3.5;
    internal const string Method = "rolling-source-mad-v1";
    internal const string SeriesMethod = "rolling-series-day-median-mad-v1";

    record AnomalyReference(DateOnly Day, double Value);
    record MeasurementSourceChange(DateOnly PreviousDay, string PreviousLabel, DateOnly NextDay, string NextLabel);
    record SensorMappingChange(DateOnly Day, DateTime EffectiveAt, string PreviousEntity, string NextEntity);
    record AnomalyContext(bool IllnessOnDay, DateOnly[] IllnessReferenceDays,
        MeasurementSourceChange? SourceChange, SensorMappingChange? MappingChange);
    record FlaggedDay(DateOnly Day, Guid Source, string Label, double Value, double Median, double Mad,
        bool High, AnomalyReference[] References, AnomalyContext? Context = null);
    internal sealed record AnomalySummary(string Method, string Metric, string Zone, DateOnly From, DateOnly End, int Days,
        int Lookback, int MinimumReference, double Threshold, int High, int Low, int Typical,
        int Missing, int Insufficient, int ZeroMad);
    record AnomalyReport(AnomalySummary Summary, string Unit, List<FlaggedDay> Flagged);
    internal sealed record SeriesAnomalySummary(string Method, Guid Source, string Dataset, string Metric, string Unit,
        string Zone, DateOnly From, DateOnly End, int Days, int Lookback, int MinimumReference, double Threshold,
        int High, int Low, int Typical, int Missing, int Insufficient, int ZeroMad, int Excluded);
    record SeriesAnomalyReport(SeriesAnomalySummary Summary, string Unit, List<FlaggedDay> Flagged);
    record SeriesDay(DateOnly Day, double? Value, bool Excluded);
    record ScanResult(int High, int Low, int Typical, int Missing, int Insufficient, int ZeroMad, int Excluded,
        List<FlaggedDay> Flagged);

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/analyses/anomalies", async (string metric, DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
            (await Analyze(metric, end, days, db, zone, false, ct)).Summary).Produces<AnomalySummary>().Produces(400);
        api.MapGet("/analyses/anomalies/days", (string metric, DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
            Analyze(metric, end, days, db, zone, true, ct)).Produces<AnomalyReport>().Produces(400);
        api.MapGet("/series/{source:guid}/anomalies", AnalyzeSeries)
            .Produces<SeriesAnomalyReport>().Produces(400).Produces(404)
            .WithDescription("Compares each day median for one series with its preceding 28 calendar days. Includes the source days and values for flagged observations.")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters!.Add(ApiContract.Unit(true));
                return Task.CompletedTask;
            });
    }

    static async Task<AnomalyReport> Analyze(string metric, DateOnly end, int days, NpgsqlDataSource db,
        TimeZoneInfo zone, bool detail, CancellationToken ct)
    {
        if (!RecoveryDay.Units.TryGetValue(metric, out var unit) || days is < 1 or > 366 || end.Year < 1990)
            throw new ArgumentException("Select a known metric and one to 366 calendar days.");

        var from = end.AddDays(1 - days);
        var start = from.AddDays(-Lookback);
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var snapshot = detail ? await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct) : null;
        var window = await Load(metric, start, end, connection, snapshot, ct);
        var scanned = Scan(window, from, days, detail, metric == "sleep" ? 60.0 : 1.0);
        if (snapshot != null)
        {
            await AddContext(scanned.Flagged, window, null, connection, snapshot, zone, ct);
            await snapshot.CommitAsync(ct);
        }
        var summary = new AnomalySummary(Method, metric, zone.Id, from, end, days, Lookback, MinimumReference,
            Threshold, scanned.High, scanned.Low, scanned.Typical, scanned.Missing, scanned.Insufficient, scanned.ZeroMad);
        return new(summary, unit, scanned.Flagged);
    }

    static async Task<IResult> AnalyzeSeries(Guid source, string dataset, string metric, DateOnly end, int days,
        HttpRequest request, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        if (source == Guid.Empty || string.IsNullOrWhiteSpace(dataset) || string.IsNullOrWhiteSpace(metric)
            || days is < 1 or > 366 || end.Year < 1990
            || !request.Query.TryGetValue("unit", out var units) || units.Count != 1)
            throw new ArgumentException("Select an exact series, its unit, and one to 366 calendar days.");

        var unit = units.ToString();
        var from = end.AddDays(1 - days);
        var args = new { source, dataset, metric, unit, from = from.AddDays(-Lookback), to = end };
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var snapshot = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var label = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT s.label FROM sources s WHERE s.id=@source AND EXISTS(
                SELECT FROM points p WHERE p.source_id=s.id AND p.dataset=@dataset AND p.metric=@metric AND p.unit=@unit
                    AND p.value > '-Infinity'::float8 AND p.value < 'Infinity'::float8
                    AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND x.day=p.day))
            """, args, snapshot, cancellationToken: ct));
        if (label == null) return Results.NotFound();
        var daily = (await connection.QueryAsync<SeriesDay>(new CommandDefinition("""
            SELECT d.day,d.median AS value,x.day IS NOT NULL AS excluded FROM (
            """ + DailySeries.Query + """
            ) d LEFT JOIN excluded_days x ON x.source_id=@source AND x.day=d.day
            """, args, snapshot, cancellationToken: ct))).ToArray();
        var window = new RecoveryBaseline(daily.Where(row => !row.Excluded && row.Value is double value && double.IsFinite(value))
            .Select(row => new Reading(row.Day, source, label, row.Value)).ToArray());
        var exclusions = daily.Where(row => row.Excluded).Select(row => row.Day).ToHashSet();
        var scanned = Scan(window, from, days, detail: true, exclusions: exclusions);
        await AddContext(scanned.Flagged, window, source, connection, snapshot, zone, ct);
        await snapshot.CommitAsync(ct);
        var summary = new SeriesAnomalySummary(SeriesMethod, source, dataset, metric, unit, zone.Id, from, end, days,
            Lookback, MinimumReference, Threshold, scanned.High, scanned.Low, scanned.Typical, scanned.Missing,
            scanned.Insufficient, scanned.ZeroMad, scanned.Excluded);
        return Results.Ok(new SeriesAnomalyReport(summary, unit, scanned.Flagged));
    }

    static async Task AddContext(List<FlaggedDay> flagged, RecoveryBaseline window, Guid? seriesSource,
        NpgsqlConnection connection, NpgsqlTransaction snapshot, TimeZoneInfo zone, CancellationToken ct)
    {
        if (flagged.Count == 0) return;
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, zone));
        var from = flagged[0].Day.AddDays(-Lookback);
        var through = flagged[^1].Day < today ? flagged[^1].Day : today;
        var journal = await JournalPeriods.Read(connection, snapshot, from, through, zone, now, ct);
        List<SensorMappingChange> mappings = [];
        if (seriesSource.HasValue && from <= through)
        {
            mappings = (await connection.QueryAsync<SensorMappingChange>(new CommandDefinition("""
                WITH changes AS (
                    SELECT p.until_at,p.entity,lead(p.entity,1,s.entity) OVER (ORDER BY p.until_at) AS next_entity
                    FROM home_entity_periods p JOIN sources s ON s.id=p.source_id WHERE p.source_id=@source
                )
                SELECT (until_at AT TIME ZONE @zone)::date AS day,until_at AS "effectiveAt",
                    entity AS "previousEntity",next_entity AS "nextEntity"
                FROM changes WHERE until_at>=@start AND until_at<=@now AND until_at<@until AND entity<>next_entity
                ORDER BY until_at DESC
                """, new { source = seriesSource.Value, zone = zone.Id, now,
                    start = Database.Midnight(from, zone), until = Database.Midnight(through.AddDays(1), zone) },
                snapshot, cancellationToken: ct))).AsList();
        }

        for (int i = 0; i < flagged.Count; i++)
        {
            var row = flagged[i];
            var illness = journal.GetValueOrDefault(row.Day)?.Illness == true;
            var illnessReferences = row.References.Where(reference => journal.GetValueOrDefault(reference.Day)?.Illness == true)
                .Select(reference => reference.Day).ToArray();
            var mapping = mappings.FirstOrDefault(change => change.Day <= row.Day && change.Day >= row.Day.AddDays(-Lookback));
            var sourceChange = seriesSource.HasValue ? null : LatestSourceChange(window, row.Day);
            if (illness || illnessReferences.Length > 0 || mapping != null || sourceChange != null)
                flagged[i] = row with { Context = new(illness, illnessReferences, sourceChange, mapping) };
        }
    }

    static MeasurementSourceChange? LatestSourceChange(RecoveryBaseline window, DateOnly day)
    {
        var next = window.On(day, null)!;
        for (int offset = 1; offset <= Lookback; offset++)
        {
            var previous = window.On(day.AddDays(-offset), null);
            if (previous?.Value is null) continue;
            if (previous.Source != next.Source)
                return new(previous.Day, previous.Label, next.Day, next.Label);
            next = previous;
        }
        return null;
    }

    static ScanResult Scan(RecoveryBaseline window, DateOnly from, int days, bool detail, double divisor = 1,
        HashSet<DateOnly>? exclusions = null)
    {
        int low = 0, high = 0, typical = 0, missing = 0, insufficient = 0, constant = 0, excluded = 0;
        var flagged = new List<FlaggedDay>();
        for (int offset = 0; offset < days; offset++)
        {
            var day = from.AddDays(offset);
            if (exclusions?.Contains(day) == true)
            {
                excluded++;
                continue;
            }
            var today = window.On(day, null);
            if (today?.Value is not double value)
            {
                missing++;
                continue;
            }
            var baseline = window.Compare(day, today.Source, null, value);
            if (baseline.Median is not double median || baseline.Mad is not double mad || !double.IsFinite(mad))
            {
                insufficient++;
                continue;
            }
            if (baseline.RobustZ is not double z)
            {
                constant++;
                continue;
            }
            if (Math.Abs(z) <= Threshold)
            {
                typical++;
                continue;
            }
            if (z > 0) high++;
            else low++;
            if (detail) flagged.Add(new(day, today.Source, today.Label, value / divisor, median / divisor, mad / divisor, z > 0,
                baseline.References.Select(r => new AnomalyReference(r.Day, r.Value / divisor)).ToArray()));
        }
        return new(high, low, typical, missing, insufficient, constant, excluded, flagged);
    }
}
