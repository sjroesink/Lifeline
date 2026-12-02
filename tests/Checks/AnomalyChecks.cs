using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class AnomalyChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid garmin, Guid other)
    {
        await sql.ExecuteAsync(
            """
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @garmin,'daily',d,'heart.rest',d::timestamp AT TIME ZONE 'UTC',
              CASE i WHEN 28 THEN 85 WHEN 29 THEN 40 WHEN 30 THEN 60 ELSE 59+2*(i%2) END,'bpm'
            FROM (SELECT i,date '2011-03-01'+i d FROM generate_series(0,31) i) dates;
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit) VALUES
              (@other,'daily','2011-04-01','heart.rest','2011-04-01T04:30:00Z',61,'bpm'),
              (@other,'daily','2011-04-03','heart.rest','2011-04-03T04:30:00Z',77,'bpm');
            INSERT INTO nights(source_id,day,seconds) SELECT @garmin,date '2011-03-01'+i,24000 FROM generate_series(0,33) i;
            """,
            new { garmin, other }
        );
        const string range = "analyses/anomalies?end=2011-04-03&days=6&metric=";
        var result = await api.GetFromJsonAsync<JsonElement>(range + "rest");
        var allowed = new HashSet<string>
        {
            "method",
            "metric",
            "zone",
            "from",
            "end",
            "days",
            "lookback",
            "minimumReference",
            "threshold",
            "high",
            "low",
            "typical",
            "missing",
            "insufficient",
            "zeroMad",
        };
        if (
            !allowed.SetEquals(result.EnumerateObject().Select(p => p.Name))
            || result.GetProperty("high").GetInt32() != 1
            || result.GetProperty("low").GetInt32() != 1
            || result.GetProperty("typical").GetInt32() != 1
            || result.GetProperty("missing").GetInt32() != 2
            || result.GetProperty("insufficient").GetInt32() != 1
            || result.GetProperty("zeroMad").GetInt32() != 0
        )
            throw new Exception(
                "Daily anomaly counts must exclude missing, ambiguous and differently sourced references."
            );
        var sleep = await api.GetFromJsonAsync<JsonElement>(range + "sleep");
        if (
            sleep.GetProperty("zeroMad").GetInt32() != 6
            || (await api.GetAsync(range + "unknown")).StatusCode != HttpStatusCode.BadRequest
        )
            throw new Exception(
                "A flat reference has no standardized score and unknown metrics are rejected."
            );
        Console.WriteLine(
            "OK aggregate anomaly counts across a clock change, both tails, source switches, missing days and zero dispersion"
        );
    }
}
