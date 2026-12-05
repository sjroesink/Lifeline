using Dapper;
using Npgsql;

namespace Life;

static class JournalPeriods
{
    internal sealed record Flags(bool Illness, bool Vacation);

    // The final day is inclusive in the entry's zone. Project the last occupied instant onto the report calendar.
    internal const string LastReportDay = """
        CASE WHEN values_json->>'last_day' IS NULL THEN 'infinity'::date ELSE
            (((((values_json->>'last_day')::date + 1)::timestamp AT TIME ZONE zone)
                - interval '1 microsecond') AT TIME ZONE @zone)::date END
        """;

    internal static async Task<Dictionary<DateOnly, Flags>> Read(NpgsqlConnection connection,
        NpgsqlTransaction tx, DateOnly from, DateOnly to, TimeZoneInfo zone, DateTime asOf, CancellationToken ct)
    {
        if (to < from) return [];
        var days = await connection.QueryAsync<(DateOnly Day, bool Illness, bool Vacation)>(new CommandDefinition($"""
            WITH periods AS MATERIALIZED (
                SELECT type,(observed_at AT TIME ZONE @zone)::date AS onset,{LastReportDay} AS last_day
                FROM entries WHERE NOT deleted AND type IN ('journal.illness','journal.vacation')
                    AND observed_at < @until AND observed_at <= @asOf
            )
            SELECT d.day::date,bool_or(type='journal.illness'),bool_or(type='journal.vacation')
            FROM periods CROSS JOIN LATERAL generate_series(greatest(onset,@from::date)::timestamp,
                least(last_day,@to::date)::timestamp,interval '1 day') d(day)
            GROUP BY d.day
            """, new { from, to, zone = zone.Id, until = Database.Midnight(to.AddDays(1), zone), asOf },
            tx, cancellationToken: ct));
        return days.ToDictionary(d => d.Day, d => new Flags(d.Illness, d.Vacation));
    }
}
