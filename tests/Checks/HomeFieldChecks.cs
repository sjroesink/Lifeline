using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;

static class HomeFieldChecks
{
    const string Entity = "climate.fixture";
    const string Credential = "synthetic-fixture";
    const string RotatedCredential = "rotated-synthetic-fixture";

    static object Row(DateTime observed, string state = "heat") => new
    {
        entity_id = Entity, state, last_updated = observed,
        attributes = new { current_temperature = 19.25, temperature = 22, temperature_unit = "°C", note = "unselected-detail" }
    };

    internal static async Task<WebApplication> StartFixture()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        bool Allowed(HttpRequest request) => request.Headers.Authorization == "Bearer " + Credential
            || request.Headers.Authorization == "Bearer " + RotatedCredential;
        app.MapGet("/api/", (HttpRequest request) => Allowed(request)
            ? Results.Ok(new { message = "API running." }) : Results.Unauthorized());
        app.MapGet("/api/states/" + Entity, (HttpRequest request) =>
            Allowed(request) ? Results.Ok(Row(DateTime.UtcNow,
                request.Headers.Authorization == "Bearer " + RotatedCredential ? "cool" : "heat")) : Results.Unauthorized());
        app.MapGet("/api/states", (HttpRequest request) => Allowed(request)
            ? Results.Ok(new[] { Row(DateTime.UtcNow) }) : Results.Unauthorized());
        app.MapGet("/api/history/period/{from}", (HttpRequest request, DateTimeOffset from) =>
        {
            if (request.Query["significant_changes_only"] != "0"
                || !Allowed(request)) return Results.BadRequest();
            if (from.Year == 2012) return HomeEntityHistoryChecks.History(request, from);
            if (request.Query["filter_entity_id"] != Entity) return Results.BadRequest();
            return from < DateTimeOffset.UtcNow.AddDays(-2) ? Results.Ok(Array.Empty<object>())
                : Results.Ok(new[] { new[] { Row(from.UtcDateTime.AddMinutes(2)) } });
        });
        await app.StartAsync();
        return app;
    }

    internal static async Task<Guid> Run(HttpClient api, NpgsqlConnection sql, DateOnly today)
    {
        var input = new { token = Credential, entity = Entity, attribute = "current_temperature", unitAttribute = "temperature_unit" };
        using var sample = await api.PostAsJsonAsync("connections/home-preview", input);
        sample.EnsureSuccessStatusCode();
        var preview = await sample.Content.ReadFromJsonAsync<JsonElement>();
        using var rejected = await api.PostAsJsonAsync("connections/home-preview", new { input.entity, token = "invalid-fixture-token" });
        if (rejected.StatusCode != HttpStatusCode.BadRequest ||
            (await rejected.Content.ReadFromJsonAsync<JsonElement>()).String("code") != "homeTokenRejected")
            throw new Exception("A rejected upstream token must preserve the owner's active session.");
        if (preview.String("value") != "19.25" || preview.String("unit") != "°C"
            || preview.GetProperty("attributes").GetArrayLength() != 2 || preview.GetRawText().Contains("unselected-detail"))
            throw new Exception("The owner preview must expose only the selected measurement and numeric field names.");
        using var invalid = await api.PostAsJsonAsync("connections/home-preview", new { input.token, input.entity, attribute = "../invalid" });
        if (invalid.StatusCode != HttpStatusCode.BadRequest) throw new Exception("Invalid field key accepted.");
        var empty = (await api.GetFromJsonAsync<HomeAccountStatus>("home-assistant/account"))!;
        if (!empty.Available || empty.Configured) throw new Exception("The fixture starts with a server and no shared token.");
        using var rejectedAccount = await api.PutAsJsonAsync("home-assistant/account", new { token = "invalid-fixture-token" });
        if (rejectedAccount.StatusCode != HttpStatusCode.BadRequest ||
            (await rejectedAccount.Content.ReadFromJsonAsync<JsonElement>()).String("code") != "homeTokenRejected")
            throw new Exception("Home Assistant must accept a token before it can replace the shared credential.");
        (await api.PutAsJsonAsync("home-assistant/account", new { input.token })).EnsureSuccessStatusCode();
        var protectedAccount = await sql.QuerySingleAsync<string>("SELECT secret FROM home_account");
        if (protectedAccount == Credential || protectedAccount.Length == 0)
            throw new Exception("The shared Home Assistant token must be protected at rest.");
        var accountStatus = await api.GetStringAsync("home-assistant/account");
        if (accountStatus.Contains(Credential, StringComparison.Ordinal) || !JsonDocument.Parse(accountStatus).RootElement.GetProperty("configured").GetBoolean())
            throw new Exception("Owner metadata must report only shared credential availability.");
        using var discovered = await api.PostAsJsonAsync("connections/discover", new { });
        if ((await discovered.Content.ReadFromJsonAsync<HomeEntityChoice[]>())?.Single().Id != Entity)
            throw new Exception("Entity discovery must use the stored Home Assistant token.");
        using var created = await api.PostAsJsonAsync("connections", new { input.token, input.entity, input.attribute,
            input.unitAttribute, kind = "ha", label = "Synthetic thermostat", startDay = today.AddDays(-3), intervalMinutes = 360 });
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var createdState = await api.PostAsJsonAsync("connections", new { input.entity, kind = "ha",
            label = "Synthetic thermostat state", startDay = today, intervalMinutes = 360 });
        createdState.EnsureSuccessStatusCode();
        var stateId = (await createdState.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var sourceAction = "connections/" + id + "/sync";
        (await api.PostAsJsonAsync(sourceAction, new { action = "pause" })).EnsureSuccessStatusCode();
        (await api.PostAsJsonAsync(sourceAction, new { action = "use-home-account" })).EnsureSuccessStatusCode();
        (await api.PutAsJsonAsync("home-assistant/account", new { token = RotatedCredential })).EnsureSuccessStatusCode();
        var paused = await sql.QuerySingleAsync<bool>("SELECT paused FROM sources WHERE id=@id", new { id });
        if (!paused || await sql.QuerySingleAsync<string>("SELECT secret FROM home_account") == protectedAccount ||
            await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM sources WHERE id IN (@id,@stateId) AND secret=''", new { id, stateId }) != 2)
            throw new Exception("Rotating a shared token must preserve paused sources and avoid duplicating the credential.");
        (await api.PostAsJsonAsync(sourceAction, new { action = "resume" })).EnsureSuccessStatusCode();
        using var sharedPreview = await api.PostAsJsonAsync("connections/home-preview", new { input.entity });
        if ((await sharedPreview.Content.ReadFromJsonAsync<JsonElement>()).String("value") != "cool")
            throw new Exception("The main-state preview must use the shared token after rotation.");
        for (var attempt = 0; ; attempt++)
        {
            if (await sql.ExecuteScalarAsync<bool>(
                """
                SELECT EXISTS(SELECT FROM points WHERE source_id=@id AND value=19.25 AND unit='°C')
                   AND EXISTS(SELECT FROM source_windows WHERE source_id=@id AND day=@old AND dataset='hourly-unsupported')
                   AND EXISTS(SELECT FROM points WHERE source_id=@stateId AND state='heat')
                """, new { id, stateId, old = today.AddDays(-3) }))
                break;
            if (attempt == 180) throw new Exception("The history worker did not import the field and record its unavailable past.");
            await Task.Delay(250);
        }
        var stored = await sql.QuerySingleAsync<string>("SELECT payload::text FROM raw_records WHERE source_id=@id AND dataset='history' LIMIT 1", new { id });
        var raw = JsonSerializer.Deserialize<JsonElement>(stored);
        if (!raw.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "at", "attribute", "entity_id", "state", "unit" })
            || raw.String("state") != "19.25" || raw.String("attribute") != input.attribute)
            throw new Exception("Raw storage must retain only the selected measurement and its origin.");
        var status = (await api.GetFromJsonAsync<JsonElement[]>("connections"))!.Single(s => s.GetProperty("id").GetGuid() == id);
        if (status.String("attribute") != input.attribute || status.String("unitAttribute") != input.unitAttribute
            || !status.GetProperty("sharedHomeCredential").GetBoolean())
            throw new Exception("Saved field selection is missing from source management.");
        using var probe = await api.PostAsJsonAsync($"connections/{id}/coverage/home-assistant/compare", new { day = today.AddDays(-1) });
        probe.EnsureSuccessStatusCode();
        if ((await probe.Content.ReadFromJsonAsync<HomeComparisonReport>())!.History?.Status != "available")
            throw new Exception("The read-only Home Assistant comparison must use the shared token.");
        var source = new SourceRow(id, "ha", "", "", Entity, 5, 0, input.attribute, input.unitAttribute);
        var live = new HomeLiveState(source);
        Point Read(string json) {
            using var document = JsonDocument.Parse(json);
            return live.Read(document.RootElement, DateTime.UtcNow)!.Points.Single();
        }
        var first = Read("""{"a":{"climate.fixture":{"s":"heat","lc":100,"a":{"current_temperature":19,"temperature":22,"temperature_unit":"°C"}}}}""");
        var changed = Read("""{"c":{"climate.fixture":{"+":{"lu":101,"a":{"current_temperature":"65.5","temperature_unit":"°F"}}}}}""");
        var missing = Read("""{"c":{"climate.fixture":{"+":{"lu":102},"-":{"a":["current_temperature"]}}}}""");
        var unavailable = Read("""{"c":{"climate.fixture":{"+":{"s":"unavailable","lc":103,"a":{"current_temperature":99}}}}}""");
        if (first.Value != 19 || changed.Value != 65.5 || changed.Unit != "°F" || missing.Value != null || missing.State != "unknown"
            || unavailable.Value != null || unavailable.State != "unavailable")
            throw new Exception("Live attribute updates, changing units or missing readings were misinterpreted.");
        Console.WriteLine("OK owner field preview, history ingestion, privacy and live thermostat attribute deltas");
        return id;
    }
}
