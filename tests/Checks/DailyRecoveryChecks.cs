using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class DailyRecoveryChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, NpgsqlDataSource db, Guid first, Guid second)
    {
        await sql.ExecuteAsync(
            """
            INSERT INTO nights(source_id,day,seconds,score) VALUES
                (@first,'2009-10-24',21600,70),(@first,'2009-10-25',25200,75),(@second,'2009-10-25',28800,88);
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit) VALUES
                (@second,'heart','2009-10-24','heart.rest','2009-10-24T05:00Z',60,'bpm'),
                (@first,'hrv','2009-10-25','hrv.night','2009-10-25T05:00Z',38,'ms'),
                (@second,'hrv','2009-10-25','hrv.night','2009-10-25T06:00Z',81,'ms'),
                (@first,'heart','2009-10-25','heart.rest','2009-10-25T05:00Z',12,'Hz'),
                (@second,'heart','2009-10-25','heart.rest','2009-10-25T06:00Z',55,'bpm'),
                (@first,'sleep','2009-10-25','deepSleepSeconds','2009-10-25T05:00Z',3500,'s'),
                (@second,'sleep','2009-10-25','deepSleepSeconds','2009-10-25T06:00Z',4700,'s'),
                (@first,'sleep','2009-10-25','sleep.respiration','2009-10-25T05:00Z',13.5,'/min'),
                (@first,'sleep','2009-10-25','unmeasurableSleepSeconds','2009-10-25T05:00Z',60,'s'),
                (@second,'sleep','2009-10-25','sleep.respiration','2009-10-25T06:00Z',14,'/min'),
                (@second,'sleep','2009-10-25','sleep.respiration','2009-10-25T07:00Z',16,'/min'),
                (@second,'heart','2009-10-26','heart.rest','2009-10-26T06:00Z',56,'bpm'),
                (@second,'hrv','2009-10-26','hrv.night','2009-10-26T06:00Z',40,'ms'),
                (@second,'hrv','2009-10-26','hrv.night','2009-10-26T07:00Z',48,'ms');
            """,
            new { first, second }
        );
        var single = await api.GetFromJsonAsync<JsonElement>("days/2009-10-24");
        var night = single.GetProperty("night");
        if (
            night.GetProperty("sourceId").GetGuid() != first
            || night.GetProperty("restingHeart").ValueKind != JsonValueKind.Null
            || single.GetProperty("sources").GetArrayLength() != 2
        )
            throw new Exception(
                "A unique sleep record must not inherit another source's heart rate."
            );
        const string day = "days/2009-10-25";
        var unavailable = await api.GetFromJsonAsync<JsonElement>(
            "days/2009-10-24?source=" + Guid.NewGuid()
        );
        if (
            unavailable.GetProperty("night").GetProperty("sourceId").ValueKind != JsonValueKind.Null
            || unavailable.GetProperty("night").GetProperty("seconds").ValueKind
                != JsonValueKind.Null
        )
            throw new Exception(
                "An explicit unavailable source must never return another device's observations."
            );
        var ambiguous = await api.GetFromJsonAsync<JsonElement>(day);
        if (
            ambiguous.GetProperty("sources").GetArrayLength() != 2
            || ambiguous.GetProperty("night").GetProperty("seconds").ValueKind != JsonValueKind.Null
            || ambiguous.GetProperty("stages").EnumerateObject().Any()
            || ambiguous.GetProperty("sleepRespiration").ValueKind != JsonValueKind.Null
        )
            throw new Exception(
                "Overlapping nights must expose a choice with no blended sleep data."
            );
        foreach (
            var (source, seconds, hrv, stage, rest) in new[]
            {
                (first, 25200, 38, 3500, (int?)null),
                (second, 28800, 81, 4700, (int?)55),
            }
        )
        {
            var detail = await api.GetFromJsonAsync<JsonElement>(day + "?source=" + source);
            var selected = detail.GetProperty("night");
            if (
                selected.GetProperty("sourceId").GetGuid() != source
                || selected.GetProperty("seconds").GetInt32() != seconds
                || selected.GetProperty("hrv").GetInt32() != hrv
                || selected.GetProperty("restingHeart").Deserialize<int?>() != rest
                || detail.GetProperty("stages").GetProperty("deepSleepSeconds").GetInt32() != stage
                || detail.GetProperty("sleepRespiration").Deserialize<double?>()
                    != (source == first ? 13.5 : (double?)null)
                || (detail.GetProperty("stages").TryGetProperty("unmeasurableSleepSeconds", out var unclassified)
                    ? unclassified.GetInt32() : (int?)null) != (source == first ? 60 : (int?)null)
            )
                throw new Exception("Selected night details and units must agree with the source.");
        }
        var trends = await api.GetFromJsonAsync<JsonElement>("trends?end=2009-10-26&days=3");
        if (
            trends.GetArrayLength() != 3
            || trends[1].GetProperty("seconds").ValueKind != JsonValueKind.Null
            || trends[2].GetProperty("movingSeconds").GetInt32() != 21600
            || trends[2].GetProperty("hrv").ValueKind != JsonValueKind.Null
            || trends[2].GetProperty("restingHeart").GetInt32() != 56
        )
            throw new Exception(
                "Trends must retain one row per day and preserve unique standalone readings."
            );
        var baseline = await api.GetFromJsonAsync<JsonElement>(
            "analyses/baseline?day=2009-10-26&metric=sleep"
        );
        var comparison = await api.GetFromJsonAsync<JsonElement>(
            "analyses/compare?end=2009-10-26&days=3"
        );
        if (
            baseline.GetProperty("count").GetInt32() != 1
            || comparison
                .GetProperty("groups")
                .EnumerateArray()
                .Sum(g => g.GetProperty("count").GetInt32()) != 1
        )
            throw new Exception(
                "Unresolved nights must not inflate personal baselines or caffeine groups."
            );
        Console.WriteLine(
            "OK daily recovery source selection, stage provenance, ambiguity, baseline and trend coverage"
        );
        using var created = await api.PostAsJsonAsync(
            "experiments",
            new
            {
                name = "Overlapping sleep measurements",
                baselineStart = "2009-10-24",
                changeStart = "2009-10-26",
                endDay = "2009-10-26",
            }
        );
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
        var studies = await api.GetFromJsonAsync<JsonElement>("experiments");
        var listed = studies.EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == id);
        var report = await api.GetFromJsonAsync<JsonElement>($"experiments/{id}/report?version=1");
        if (
            listed.GetProperty("baseline_n").GetInt32() != 1
            || listed.GetProperty("baseline_minutes").GetDouble() != 360
            || report.GetProperty("baseline").GetProperty("available").GetInt32() != 1
            || report.GetProperty("points").GetArrayLength() != 3
        )
            throw new Exception(
                "The study list and versioned report must count each calendar day once."
            );
        Console.WriteLine(
            "OK study listings and phase reports exclude ambiguous nights from the sample"
        );
        await sql.ExecuteAsync(
            """
            INSERT INTO raw_records(source_id,dataset,day,hash,payload) VALUES
                (@first,'sleep','2008-02-01','fixture','{"dailySleepDTO":{"unmeasurableSleepSeconds":0}}'),
                (@first,'sleep','2008-02-02','fixture','{"averageRespirationValue":14.5}'),
                (@first,'sleep','2008-02-03','fixture','{"averageRespirationValue":null}'),
                (@first,'sleep','2008-02-04','fixture','{"averageRespirationValue":13}');
            INSERT INTO excluded_days VALUES(@first,'2008-02-04');
            DELETE FROM migrations WHERE name LIKE '%.018.sql';
            """, new { first }
        );
        await Database.Initialize(db);
        if (!await sql.ExecuteScalarAsync<bool>(
            """
            SELECT array_agg(day ORDER BY day)=ARRAY[date '2008-02-01',date '2008-02-02']
            FROM sync_jobs WHERE source_id=@first AND day BETWEEN '2008-02-01' AND '2008-02-04' AND due_at<=now()
            """, new { first }))
            throw new Exception("Only eligible dates with supported historical sleep measurements should be revisited.");
    }
}
