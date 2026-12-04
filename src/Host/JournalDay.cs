using System.Data;
using Dapper;
using Npgsql;

namespace Life;

static class JournalDay
{
    record EndCandidate(Guid Id, string Until, string Zone);

    internal static async Task<IResult> Read(DateOnly day, bool? includeOngoing, NpgsqlDataSource db, TimeZoneInfo zone)
    {
        var start = Database.Midnight(day, zone);
        var end = Database.Midnight(day.AddDays(1), zone);
        const string startsToday = "observed_at>=@start AND observed_at<@end";
        if (includeOngoing != true)
            return await Database.List(db, $"SELECT {Journal.Projection} FROM entries WHERE NOT deleted AND {startsToday} ORDER BY observed_at DESC,id",
                new { start, end });

        await using var connection = await db.OpenConnectionAsync();
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        // PostgreSQL can discard earlier offset-qualified ends. Keep the boundary for sub-microsecond source precision.
        var candidates = await connection.QueryAsync<EndCandidate>("""
            SELECT id,values_json->>'end' AS until,zone FROM entries
            WHERE NOT deleted AND type IN ('symptom','headache','energy','mood') AND observed_at<@start
              AND values_json->>'end' IS NOT NULL
              AND CASE WHEN values_json->>'end' ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T.*(Z|[+-][0-9]{2}:[0-9]{2})$'
                         AND pg_input_is_valid(values_json->>'end','timestamptz')
                       THEN (values_json->>'end')::timestamptz >= @start ELSE true END
            """, new { start }, tx);
        var timedIds = candidates.Where(c => SymptomEpisode.EndUtc(c.Until, c.Zone) > start).Select(c => c.Id).ToArray();
        var result = await Database.List(connection, $"""
            SELECT {Journal.Projection} FROM entries WHERE NOT deleted AND (
                ({startsToday}) OR id=ANY(@timedIds) OR
                (observed_at<@start AND type IN ('journal.illness','journal.vacation') AND
                 CASE WHEN type IN ('journal.illness','journal.vacation') AND values_json->>'last_day' IS NOT NULL
                      THEN ((values_json->>'last_day')::date+1)::timestamp AT TIME ZONE zone > @start ELSE true END))
            ORDER BY observed_at DESC,id
            """, new { start, end, timedIds }, tx);
        await tx.CommitAsync();
        return result;
    }
}
