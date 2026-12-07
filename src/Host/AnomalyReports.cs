using static Life.RecoveryBaseline;
using Npgsql;

namespace Life;

static class AnomalyReports
{

    internal const double Threshold = 3.5;
    internal const string Method = "rolling-source-mad-v1";

    record AnomalyReference(DateOnly Day, double Value);
    record FlaggedDay(DateOnly Day, Guid Source, string Label, double Value, double Median, double Mad,
        bool High, AnomalyReference[] References);
    internal sealed record AnomalySummary(string Method, string Metric, string Zone, DateOnly From, DateOnly End, int Days,
        int Lookback, int MinimumReference, double Threshold, int High, int Low, int Typical,
        int Missing, int Insufficient, int ZeroMad);
    record AnomalyReport(AnomalySummary Summary, string Unit, List<FlaggedDay> Flagged);

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/analyses/anomalies", async (string metric, DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
            (await Analyze(metric, end, days, db, zone, false, ct)).Summary).Produces<AnomalySummary>().Produces(400);
        api.MapGet("/analyses/anomalies/days", (string metric, DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
            Analyze(metric, end, days, db, zone, true, ct)).Produces<AnomalyReport>().Produces(400);
    }

    static async Task<AnomalyReport> Analyze(string metric, DateOnly end, int days, NpgsqlDataSource db,
        TimeZoneInfo zone, bool detail, CancellationToken ct)
    {
        if (!RecoveryDay.Units.TryGetValue(metric, out var unit) || days is < 1 or > 366 || end.Year < 1990)
            throw new ArgumentException("Select a known metric and one to 366 calendar days.");

        var from = end.AddDays(1 - days);
        var start = from.AddDays(-Lookback);
        var window = await Load(metric, start, end, db, ct);
        var divisor = metric == "sleep" ? 60.0 : 1.0;
        int low = 0, high = 0, typical = 0, missing = 0, insufficient = 0, constant = 0;
        var flagged = new List<FlaggedDay>();
        for (int offset = 0; offset < days; offset++)
        {
            var day = from.AddDays(offset);
            var today = window.On(day, null);
            if (today?.Value is not double value)
            {
                missing++;
                continue;
            }
            var baseline = window.Compare(day, today.Source, null, value);
            if (baseline.Median is not double median || baseline.Mad is not double mad)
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
        var summary = new AnomalySummary(Method, metric, zone.Id, from, end, days, Lookback,
            MinimumReference, Threshold, high, low, typical, missing, insufficient, constant);
        return new(summary, unit, flagged);
    }
}
