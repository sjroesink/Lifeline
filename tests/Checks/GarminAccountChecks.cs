using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

static class GarminAccountChecks
{
    public static async Task Run(
        HttpClient http,
        NpgsqlConnection sql,
        IDataProtectionProvider keys,
        DateOnly today
    )
    {
        var source = new
        {
            kind = "garmin-extra",
            label = "Weight",
            entity = "weight",
            startDay = today,
            intervalMinutes = 360,
        };
        if (
            await http.GetStringAsync("garmin/account") != "{\"configured\":false}"
            || (await http.PostAsJsonAsync("connections", source)).StatusCode
                != HttpStatusCode.Conflict
        )
            throw new Exception("Restored datasets must require a fresh shared key.");

        (
            await http.PutAsJsonAsync("garmin/account", new { token = "synthetic-first" })
        ).EnsureSuccessStatusCode();
        var results = await Task.WhenAll(
            http.PostAsJsonAsync("connections", source),
            http.PostAsJsonAsync("connections", source)
        );
        if (
            results.Count(r => r.IsSuccessStatusCode) != 1
            || results.Count(r => r.StatusCode == HttpStatusCode.Conflict) != 1
        )
            throw new Exception("Concurrent dataset selection must create exactly one source.");
        (
            await http.PostAsJsonAsync(
                "connections",
                new
                {
                    kind = "garmin-extra",
                    label = "Activities",
                    entity = "activities",
                    startDay = today,
                    intervalMinutes = 360,
                }
            )
        ).EnsureSuccessStatusCode();
        var weightId = await sql.ExecuteScalarAsync<Guid>(
            "SELECT id FROM sources WHERE kind='garmin-extra' AND entity='weight'"
        );
        (
            await http.PostAsJsonAsync($"connections/{weightId}/sync", new { action = "pause" })
        ).EnsureSuccessStatusCode();
        (
            await http.PutAsJsonAsync("garmin/account", new { token = "synthetic-replacement" })
        ).EnsureSuccessStatusCode();
        var protectedKey = await sql.QuerySingleAsync<string>("SELECT secret FROM garmin_account");
        if (
            keys.CreateProtector("source-credentials").Unprotect(protectedKey)
                != "synthetic-replacement"
            || await http.GetStringAsync("garmin/account") != "{\"configured\":true}"
            || !await sql.ExecuteScalarAsync<bool>(
                "SELECT bool_and(secret='') FROM sources WHERE kind IN ('garmin','garmin-extra')"
            )
            || !await sql.ExecuteScalarAsync<bool>(
                "SELECT paused FROM sources WHERE id=@weightId",
                new { weightId }
            )
        )
            throw new Exception(
                "Key rotation must be shared, private and preserve disabled datasets."
            );
        var first = today.AddYears(-4);
        await sql.ExecuteAsync(
            """
            INSERT INTO excluded_days VALUES(@weightId,@first::date+1);
            INSERT INTO sync_jobs(source_id,day,due_at,last_error)
                VALUES(@weightId,@first::date+2,'infinity','Fixture backoff');
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
                VALUES(@weightId,'weight',@first::date+2,'weight',now(),72,'kg');
            UPDATE sources SET next_run='infinity' WHERE id=@weightId
            """, new { weightId, first });
        async Task<JsonElement> Extend(DateOnly from)
        {
            using var response = await http.PostAsJsonAsync($"connections/{weightId}/sync",
                new { action = "extend-history", from });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var extensions = await Task.WhenAll(Extend(first), Extend(first.AddDays(40)));
        var replay = await Extend(first);
        if (extensions.Sum(r => r.GetProperty("queued").GetInt32()) != today.DayNumber - first.DayNumber - 2
            || replay.GetProperty("queued").GetInt32() != 0
            || replay.GetProperty("startDay").GetDateTime().Date != first.ToDateTime(TimeOnly.MinValue)
            || !await sql.ExecuteScalarAsync<bool>(
                """
                SELECT paused AND start_day=@first AND backfill_day=@today::date+1 AND next_run='infinity'
                    AND NOT EXISTS(SELECT FROM sync_jobs WHERE source_id=@weightId AND day=@first::date+1)
                    AND EXISTS(SELECT FROM sync_jobs WHERE source_id=@weightId AND day=@first::date+2
                        AND due_at='infinity' AND last_error='Fixture backoff')
                    AND EXISTS(SELECT FROM points WHERE source_id=@weightId AND day=@first::date+2 AND value=72)
                FROM sources WHERE id=@weightId
                """, new { weightId, first, today }))
            throw new Exception("Extending history must preserve retries, exclusions, pause, cursor and measurements on concurrent replay.");
        using var invalid = await http.PostAsJsonAsync($"connections/{weightId}/sync",
            new { action = "extend-history", from = today.AddDays(1) });
        if (invalid.StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("A future history start must be rejected.");
        (
            await http.PostAsJsonAsync($"connections/{weightId}/sync", new { action = "resume" })
        ).EnsureSuccessStatusCode();
        if (
            await sql.ExecuteScalarAsync<bool>(
                "SELECT paused FROM sources WHERE id=@weightId",
                new { weightId }
            )
        )
            throw new Exception("Reselecting a dataset must resume the original source.");
        Console.WriteLine(
            "OK one protected Garmin key supports multiple independently selectable datasets"
        );
    }
}
