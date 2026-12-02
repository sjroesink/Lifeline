using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class IllnessAnalysisChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid garmin, Guid ha)
    {
        await sql.ExecuteAsync(
            """
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'journal.illness',1,at,at,'Europe/Amsterdam',jsonb_build_object('last_day',last_day),'fixture'
            FROM (VALUES
                ('2016-10-29T22:30Z'::timestamptz,'2016-10-30'),('2016-10-30T06:00Z','2016-10-30'),
                ('2016-11-03T08:00Z','2016-11-05'),('2016-12-20T08:00Z','2016-12-20')
            ) e(at,last_day);
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @garmin,'heart',d,'heart.rest',d::timestamp AT TIME ZONE 'UTC',
                CASE WHEN i BETWEEN -7 AND 0 THEN 67+i WHEN i=-35 THEN 99 ELSE 58 END,'bpm'
            FROM (SELECT i,date '2016-10-30'+i d FROM generate_series(-35,0) i) days;
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            VALUES(@ha,'heart','2016-10-29','heart.rest','2016-10-29T07:00Z',60,'bpm');
            """,
            new { garmin, ha }
        );
        const string path = "analyses/rest-before-illness?end=2016-12-20&days=53";
        var report = await api.GetFromJsonAsync<JsonElement>(path);
        var days = report.GetProperty("days");
        if (
            report.GetProperty("episodes").GetInt32() != 3
            || report.GetProperty("eligible").GetInt32() != 1
            || report.GetProperty("overlap").GetInt32() != 1
            || report.GetProperty("missingBaseline").GetInt32() != 1
            || days.GetArrayLength() != 8
            || days[0].GetProperty("offsetDay").GetInt32() != -7
            || days[0].GetProperty("medianChange").GetDouble() != 2
            || days[6].GetProperty("n").GetInt32() != 0
            || days[7].GetProperty("medianBpm").GetInt32() != 67
            || days[7].GetProperty("medianChange").GetDouble() != 9
        )
            throw new Exception(
                "The illness profile must use distinct local onsets, prior medians, comparable sources and eligible reference windows."
            );
        await sql.ExecuteAsync(
            "UPDATE points SET value=NULL WHERE source_id=@garmin AND day BETWEEN '2016-09-25' AND '2016-10-10' AND metric='heart.rest'",
            new { garmin }
        );
        var incomplete = await api.GetFromJsonAsync<JsonElement>(path);
        if (
            incomplete.GetProperty("eligible").GetInt32() != 0
            || incomplete
                .GetProperty("days")
                .EnumerateArray()
                .Any(d => d.GetProperty("medianChange").ValueKind != JsonValueKind.Null)
        )
            throw new Exception(
                "Insufficient baseline coverage must suppress the change estimates."
            );
        Console.WriteLine(
            "OK pre-illness resting heart profile handles clock changes, duplicate onsets, overlap, source ambiguity and missing baselines"
        );
    }
}
