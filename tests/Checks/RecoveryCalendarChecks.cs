using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class RecoveryCalendarChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid watch, Guid other)
    {
        await sql.ExecuteAsync("""
            INSERT INTO nights(source_id,day,seconds,score)
            SELECT @watch,date '2000-01-01'+i,18000,72 FROM generate_series(0,5) i
            UNION ALL SELECT @watch,date '2000-02-01'+i,36000,80 FROM generate_series(0,5) i;
            INSERT INTO nights(source_id,day,seconds) VALUES (@other,'2000-01-06',12000),(@other,'2000-02-29',12000);
            INSERT INTO excluded_days VALUES(@other,'2000-02-29');
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @watch,'hrv',date '2000-02-01'+i,'hrv.night',(date '2000-02-01'+i)::timestamp,45,'ms'
            FROM generate_series(0,4) i;
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            VALUES(@watch,'hrv','2000-02-05','hrv.night','2000-02-05T05:30Z',55,'ms');
            """, new { watch, other });
        const string path = "analyses/recovery-year?year=2000&metric=";
        var annual = await api.GetFromJsonAsync<JsonElement>(path + "sleep");
        var months = annual.GetProperty("months");
        var jan = months[0].GetProperty("coverage");
        var feb = months[1].GetProperty("coverage");
        var total = annual.GetProperty("total");
        if (annual.GetProperty("unit").GetString() != "min" || months.GetArrayLength() != 12
            || jan.GetProperty("available").GetInt32() != 5 || jan.GetProperty("missing").GetInt32() != 25
            || jan.GetProperty("overlapping").GetInt32() != 1 || jan.GetProperty("median").GetDouble() != 300
            || feb.GetProperty("elapsed").GetInt32() != 29 || feb.GetProperty("available").GetInt32() != 6
            || feb.GetProperty("missing").GetInt32() != 23 || total.GetProperty("median").GetDouble() != 600
            || total.GetProperty("elapsed").GetInt32() != 366 || total.GetProperty("available").GetInt32() != 11)
            throw new Exception("Recovery calendars must weight individual days and distinguish source overlaps, erasures and leap days.");
        var pinned = await api.GetFromJsonAsync<JsonElement>(path + "sleep&source=" + watch);
        if (pinned.GetProperty("months")[0].GetProperty("coverage").GetProperty("overlapping").GetInt32() != 0
            || pinned.GetProperty("total").GetProperty("available").GetInt32() != 12
            || pinned.GetProperty("total").GetProperty("median").GetDouble() != 450)
            throw new Exception("Selecting a watch must recover only its unambiguous days.");
        var hrv = await api.GetFromJsonAsync<JsonElement>(path + "hrv&source=" + watch);
        var partial = hrv.GetProperty("months")[1].GetProperty("coverage");
        if (partial.GetProperty("available").GetInt32() != 4 || partial.GetProperty("median").ValueKind != JsonValueKind.Null)
            throw new Exception("A repeated daily value must be excluded and sparse months must retain their measured-day counts.");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam")));
        var current = await api.GetFromJsonAsync<JsonElement>($"analyses/recovery-year?year={today.Year}&metric=rest");
        if (current.GetProperty("through").GetDateTime().Date != today.ToDateTime(TimeOnly.MinValue)
            || current.GetProperty("total").GetProperty("elapsed").GetInt32() != today.DayOfYear
            || current.GetProperty("months")[today.Month-1].GetProperty("coverage").GetProperty("elapsed").GetInt32() != today.Day
            || current.GetProperty("months").EnumerateArray().Skip(today.Month).Any(m => m.GetProperty("coverage").GetProperty("elapsed").GetInt32() != 0))
            throw new Exception("Future days must stay outside the calendar coverage denominator.");
        foreach (var query in new[] { "year=1989&metric=sleep", $"year={today.Year+1}&metric=sleep", "year=2000&metric=unsupported" })
            if ((await api.GetAsync("analyses/recovery-year?" + query)).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("The recovery calendar must reject unknown metrics and unsupported years.");
        Console.WriteLine("OK monthly recovery coverage, pinned and overlapping sources, sparse samples, leap years and annual daily medians");
    }
}
