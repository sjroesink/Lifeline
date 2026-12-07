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
    record FlaggedDay(DateOnly Day, Guid Source, string Label, double Value, double Median, double Mad,
        bool High, AnomalyReference[] References);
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
        var window = await Load(metric, start, end, db, ct);
        var scanned = Scan(window, from, days, detail, metric == "sleep" ? 60.0 : 1.0);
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
        await snapshot.CommitAsync(ct);

        var window = new RecoveryBaseline(daily.Where(row => !row.Excluded && row.Value is double value && double.IsFinite(value))
            .Select(row => new Reading(row.Day, source, label, row.Value)).ToArray());
        var exclusions = daily.Where(row => row.Excluded).Select(row => row.Day).ToHashSet();
        var scanned = Scan(window, from, days, detail: true, exclusions: exclusions);
        var summary = new SeriesAnomalySummary(SeriesMethod, source, dataset, metric, unit, zone.Id, from, end, days,
            Lookback, MinimumReference, Threshold, scanned.High, scanned.Low, scanned.Typical, scanned.Missing,
            scanned.Insufficient, scanned.ZeroMad, scanned.Excluded);
        return Results.Ok(new SeriesAnomalyReport(summary, unit, scanned.Flagged));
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
