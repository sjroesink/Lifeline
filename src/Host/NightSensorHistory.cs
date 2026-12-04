using System.Text.Json.Serialization;
using Dapper;
using Npgsql;

namespace Life;

static class NightSensorHistory
{
    const int PageSize = 100;
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal sealed record NightSensorInterval(DateTime Starts, DateTime Ends, string Kind, double? Value, string? State, string? Unit);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal sealed record NightSensorPage(NightSensorInterval[] Intervals, int? NextOffset);

    internal static async Task<IResult> Read(DateOnly day, Guid nightSource, Guid sensor, int? offset,
        NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        if (offset is < 0 or > int.MaxValue - PageSize)
            throw new ArgumentException("Choose a valid night history offset.");
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var night = await connection.QuerySingleOrDefaultAsync<Bounds>(new CommandDefinition("""
            SELECT start_at AS starts,end_at AS ends FROM nights n
            WHERE source_id=@nightSource AND day=@day AND end_at>start_at
                AND NOT EXISTS(SELECT FROM excluded_days WHERE source_id=n.source_id AND day=n.day)
                AND EXISTS(SELECT FROM sources WHERE id=@sensor AND kind='ha')
            """, new { day, nightSource, sensor }, tx, cancellationToken: ct));
        if (night == null) return Results.NotFound();
        var skip = offset ?? 0;
        var rows = (await connection.QueryAsync<NightSensorInterval>(new CommandDefinition("""
            WITH segments AS (
                SELECT starts,ends,CASE WHEN value>'-Infinity'::float8 AND value<'Infinity'::float8 THEN 'numeric'
                    WHEN lower(btrim(coalesce(state,''))) IN ('unknown','unavailable','') OR value IS NOT NULL THEN 'unavailable'
                    ELSE 'state' END AS kind,
                    CASE WHEN value>'-Infinity'::float8 AND value<'Infinity'::float8 THEN value END AS value,state,unit
                FROM night_environment_segments(@starts,@ends,@zone,@sensor)
            ), boundaries AS (
                SELECT lag(ends,1,@starts) OVER(ORDER BY starts) AS previous_end,starts FROM
                    (SELECT starts,ends FROM segments UNION ALL SELECT @ends,@ends) edges
            ), intervals AS (
                SELECT starts,ends,kind,value,CASE WHEN kind IN ('unavailable','state') THEN state END AS state,unit FROM segments
                UNION ALL SELECT previous_end,starts,'gap',NULL,NULL,NULL FROM boundaries WHERE previous_end<starts
                UNION ALL SELECT p.observed_at,p.observed_at+interval '1 hour','hourly',p.value,NULL,p.unit
                FROM points p WHERE source_id=@sensor AND dataset='hourly' AND metric='environment.hour.mean'
                    AND day BETWEEN ((@starts-interval '1 hour') AT TIME ZONE @zone)::date AND (@ends AT TIME ZONE @zone)::date
                    AND p.observed_at<@ends AND p.observed_at+interval '1 hour'>@starts
                    AND value>'-Infinity'::float8 AND value<'Infinity'::float8
                    AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND
                        (x.day=p.day OR x.day BETWEEN (p.observed_at AT TIME ZONE @zone)::date AND
                        ((p.observed_at+interval '1 hour'-interval '1 microsecond') AT TIME ZONE @zone)::date))
            )
            SELECT starts,ends,kind,value,state,unit FROM intervals ORDER BY starts,kind,ends,unit LIMIT @take OFFSET @skip
            """, new { night.Starts, night.Ends, sensor, zone = zone.Id, skip, take = PageSize + 1 }, tx, cancellationToken: ct))).AsList();
        await tx.CommitAsync(ct);
        return Results.Ok(new NightSensorPage(rows.Take(PageSize).ToArray(), rows.Count > PageSize ? skip + PageSize : null));
    }

    sealed record Bounds(DateTime Starts, DateTime Ends);
}
