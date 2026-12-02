using System.Net;
using System.Net.Http.Json;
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
