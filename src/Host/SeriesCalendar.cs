using Dapper;
using Npgsql;

namespace Life;

static class SeriesCalendar
{
    internal const int MaximumDays = 3660;

    internal static bool ValidRange(DateOnly from, DateOnly to) =>
        from.Year >= 1990 && to.Year <= 9998 && from <= to && to.DayNumber - from.DayNumber < MaximumDays;

    internal static async Task<IResult> Read(Guid source, string dataset, string metric, DateOnly from, DateOnly to,
        string groupBy, HttpRequest request, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!ValidRange(from, to))
            throw new ArgumentException("Select an ordered calendar range of up to 3,660 days.");
        if (groupBy is not ("week" or "month" or "year"))
            throw new ArgumentException("Group the calendar by week, month or year.");
        if (!request.Query.TryGetValue("unit", out var unit) || unit.Count != 1)
            throw new ArgumentException("Select the measurement unit for this series.");

        await using var connection = await db.OpenConnectionAsync(ct);
        var periods = await connection.QueryAsync<SeriesCalendarBucket>(new CommandDefinition("""
            WITH days AS (
                SELECT d.*, date_trunc(@groupBy,d.day::timestamp)::date AS period,
                    x.day IS NOT NULL AS excluded
                FROM (
            """ + DailySeries.Query + """
                ) d LEFT JOIN excluded_days x ON x.source_id=@source AND x.day=d.day
            )
            SELECT period, min(day) AS "from", max(day) AS "to",
                (period + ('1 ' || @groupBy)::interval)::date - period AS "calendarDays",
                count(*) AS possible, count(median) AS reported,
                count(*) FILTER (WHERE excluded) AS excluded,
                min(median) AS minimum,
                percentile_cont(0.5) WITHIN GROUP (ORDER BY median) AS median,
                max(median) AS maximum
            FROM days GROUP BY period ORDER BY period
            """, new { source, dataset, metric, unit = unit.ToString(), from, to, groupBy }, cancellationToken: ct));
        return Results.Ok(periods);
    }
}
