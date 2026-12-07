using System.Data;
using Dapper;
using Npgsql;

namespace Life;

static class PeriodReports
{
    internal const int MinimumDays = 5;
    internal const string JournalMethod = "period-journal-daily-v1";
    internal const string SeriesMethod = "period-series-day-median-v1";
    internal const string RecoveryMethod = "daily-period-summary-v1";

    internal sealed record Metric(string Key, string Unit, int N, int Missing, double? Median, double? Mean);

    internal sealed record Period(DateOnly From, DateOnly To, int Days, Metric[] Metrics);
    internal sealed record Difference(string Key, string Unit, double? MedianChange);

    static Metric SummarizeMetric(string key, string unit, double?[] daily)
    {
        var values = daily.OfType<double>().Where(double.IsFinite).ToArray();
        var missing = daily.Length - values.Length;
        if (values.Length < MinimumDays) return new(key, unit, values.Length, missing, null, null);
        var median = Statistics.Median(values);
        var mean = values.Average();
        if (!double.IsFinite(mean))
        {
            var scale = values.Max(Math.Abs);
            mean = values.Average(value => value / scale) * scale;
        }
        return new(key, unit, values.Length, missing, median, mean);
    }

    internal static double? MedianChange(double? selected, double? reference) =>
        selected - reference is double change && double.IsFinite(change) ? change : null;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/analyses/recovery-year", RecoveryCalendar.Read);
        api.MapGet(
            "/analyses/periods",
            async (
                DateOnly from,
                DateOnly to,
                DateOnly? referenceFrom,
                DateOnly? referenceTo,
                Guid? source,
                string? metric,
                string? dataset,
                string? recoveryMetric,
                string? journalType,
                int? journalVersion,
                string? journalField,
                string? journalOperation,
                HttpRequest request,
                NpgsqlDataSource db,
                TimeZoneInfo zone,
                CancellationToken ct
            ) =>
            {
                ValidateRange(from, to);
                var hasUnit = request.Query.TryGetValue("unit", out var unit);
                var hasSeries = source.HasValue || dataset != null || metric != null || hasUnit;
                if (hasSeries && (source == null || source == Guid.Empty || string.IsNullOrWhiteSpace(dataset)
                    || string.IsNullOrWhiteSpace(metric) || !hasUnit || unit.Count != 1))
                    throw new ArgumentException("Select a series with its source, dataset, metric and unit.");
                JournalCorrelationAxis? journal = null;
                if (journalType != null || journalVersion.HasValue || journalField != null || journalOperation != null)
                {
                    if (journalType == null || journalVersion == null || journalField == null || journalOperation == null)
                        throw new ArgumentException("Select a complete journal field and its daily aggregation.");
                    journal = new(journalType, journalVersion.Value, journalField, journalOperation);
                    journal.Validate();
                }
                if (recoveryMetric != null && !RecoveryDay.Units.ContainsKey(recoveryMetric))
                    throw new ArgumentException("Select a known recovery metric.");
                if ((hasSeries && journal != null) || (recoveryMetric != null && (hasSeries || journal != null)))
                    throw new ArgumentException("Choose one kind of period comparison.");
                if (referenceFrom.HasValue != referenceTo.HasValue)
                    throw new ArgumentException("Provide both reference dates.");
                if (referenceFrom is DateOnly start && referenceTo is DateOnly end)
                {
                    ValidateRange(start, end);
                    if (end >= from)
                        throw new ArgumentException(
                            "The reference period must end before the selected period begins."
                        );
                }
                await using var connection = await db.OpenConnectionAsync(ct);
                await using var snapshot = await connection.BeginTransactionAsync(
                    IsolationLevel.RepeatableRead, ct
                );
                async Task<Period> Summarize(DateOnly start, DateOnly end)
                {
                    if (journal != null)
                    {
                        var readings = await JournalCorrelation.Read(connection, snapshot, journal, start, end, zone, ct);
                        return new Period(start, end, readings.Values.Length, [SummarizeMetric(journal.Field, readings.Unit, readings.Values)]);
                    }
                    if (hasSeries)
                    {
                        var medians = (await connection.QueryAsync<double?>(new CommandDefinition(
                            "SELECT median FROM (" + DailySeries.Query + ") d ORDER BY day",
                            new { source, dataset, metric, unit = unit.ToString(), from = start, to = end },
                            snapshot, cancellationToken: ct))).ToArray();
                        return new Period(start, end, medians.Length, [SummarizeMetric(metric!, unit.ToString(), medians)]);
                    }
                    var days = await RecoveryDay.Load(connection, start, end, snapshot);
                    var metrics = RecoveryDay
                        .Units.Where(item => recoveryMetric == null || item.Key == recoveryMetric)
                        .Select(item => SummarizeMetric(item.Key, item.Value, days.Select(d => d.Value(item.Key)).ToArray()))
                        .ToArray();
                    return new Period(start, end, days.Length, metrics);
                }
                var selected = await Summarize(from, to);
                var reference = referenceFrom.HasValue
                    ? await Summarize(referenceFrom.Value, referenceTo!.Value)
                    : null;
                await snapshot.CommitAsync();
                var differences = reference?.Metrics.Zip(selected.Metrics, (earlier, later) =>
                    new Difference(later.Key, later.Unit, MedianChange(later.Median, earlier.Median)));
                return Results.Ok(
                    new
                    {
                        method = journal != null ? JournalMethod : hasSeries ? SeriesMethod : RecoveryMethod,
                        series = hasSeries ? new { source, dataset, metric, unit = unit.ToString() } : null,
                        zone = zone.Id,
                        minimumDays = MinimumDays,
                        selected,
                        reference,
                        differences,
                    }
                );
            }
        ).AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters!.Add(ApiContract.Unit(false));
            return Task.CompletedTask;
        });
    }

    internal static void ValidateRange(DateOnly from, DateOnly to)
    {
        if (to.DayNumber - from.DayNumber is < 0 or >= 366)
            throw new ArgumentException("Select between one and 366 calendar days per period.");
    }
}
