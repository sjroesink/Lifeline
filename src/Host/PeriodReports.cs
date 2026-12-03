using System.Data;
using Npgsql;

namespace Life;

static class PeriodReports
{
    internal const int MinimumDays = 5;

    record Metric(string Key, string Unit, int N, int Missing, double? Median, double? Mean);

    record Period(DateOnly From, DateOnly To, int Days, Metric[] Metrics);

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
                NpgsqlDataSource db,
                TimeZoneInfo zone
            ) =>
            {
                ValidateRange(from, to);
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
                await using var connection = await db.OpenConnectionAsync();
                await using var snapshot = await connection.BeginTransactionAsync(
                    IsolationLevel.RepeatableRead
                );
                async Task<Period> Summarize(DateOnly start, DateOnly end)
                {
                    var days = await RecoveryDay.Load(connection, start, end, snapshot);
                    var metrics = RecoveryDay
                        .Units.Select(metric =>
                        {
                            var values = days.Select(d => d.Value(metric.Key))
                                .OfType<double>()
                                .ToArray();
                            return new Metric(
                                metric.Key,
                                metric.Value,
                                values.Length,
                                days.Length - values.Length,
                                values.Length >= MinimumDays ? Statistics.Median(values) : null,
                                values.Length >= MinimumDays ? values.Average() : null
                            );
                        })
                        .ToArray();
                    return new Period(start, end, days.Length, metrics);
                }
                var selected = await Summarize(from, to);
                var reference = referenceFrom.HasValue
                    ? await Summarize(referenceFrom.Value, referenceTo!.Value)
                    : null;
                await snapshot.CommitAsync();
                var differences = reference?.Metrics.Zip(selected.Metrics, (earlier, later) =>
                    new
                    {
                        later.Key,
                        later.Unit,
                        medianChange = later.Median - earlier.Median,
                    }
                );
                return Results.Ok(
                    new
                    {
                        method = "daily-period-summary-v1",
                        zone = zone.Id,
                        minimumDays = MinimumDays,
                        selected,
                        reference,
                        differences,
                    }
                );
            }
        );
    }

    internal static void ValidateRange(DateOnly from, DateOnly to)
    {
        if (to.DayNumber - from.DayNumber is < 0 or >= 366)
            throw new ArgumentException("Select between one and 366 calendar days per period.");
    }
}
