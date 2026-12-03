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

    static object Row(DateTime observed) => new
    {
        entity_id = Entity, state = "heat", last_updated = observed,
        attributes = new { current_temperature = 19.25, temperature = 22, temperature_unit = "°C", note = "unselected-detail" }
    };

    internal static async Task<WebApplication> StartFixture()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapGet("/api/states/" + Entity, (HttpRequest request) =>
            request.Headers.Authorization == "Bearer " + Credential ? Results.Ok(Row(DateTime.UtcNow)) : Results.Unauthorized());
        app.MapGet("/api/history/period/{from}", (HttpRequest request, DateTimeOffset from) =>
        {
            if (request.Query["significant_changes_only"] != "0"
                || request.Headers.Authorization != "Bearer " + Credential) return Results.BadRequest();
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
        using var created = await api.PostAsJsonAsync("connections", new { input.token, input.entity, input.attribute,
            input.unitAttribute, kind = "ha", label = "Synthetic thermostat", startDay = today.AddDays(-3), intervalMinutes = 360 });
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        for (var attempt = 0; ; attempt++)
        {
            if (await sql.ExecuteScalarAsync<bool>(
                """
                SELECT EXISTS(SELECT FROM points WHERE source_id=@id AND value=19.25 AND unit='°C')
                   AND EXISTS(SELECT FROM source_windows WHERE source_id=@id AND day=@old AND dataset='hourly-unsupported')
                """, new { id, old = today.AddDays(-3) }))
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
        if (status.String("attribute") != input.attribute || status.String("unitAttribute") != input.unitAttribute)
            throw new Exception("Saved field selection is missing from source management.");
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
