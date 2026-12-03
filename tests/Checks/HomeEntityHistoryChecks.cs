using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Microsoft.AspNetCore.Http;
using Npgsql;

static class HomeEntityHistoryChecks
{
    const string First = "climate.fixture";
    const string Second = "climate.fixture_middle";
    const string Last = "climate.fixture_final";
    static readonly DateTimeOffset Summer = DateTimeOffset.Parse("2012-10-28T02:30:00+02:00");
    static readonly DateTimeOffset Winter = DateTimeOffset.Parse("2012-10-28T02:30:00+01:00");

    internal static IResult History(HttpRequest request, DateTimeOffset from)
    {
        var (entity, value) = from < Summer ? (First, 10) : from < Winter ? (Second, 20) : (Last, 30);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime);
        var until = new DateTimeOffset(Database.Midnight(day.AddDays(1), zone));
        if (from < Winter && Winter < until) until = Winter;
        if (from < Summer && Summer < until) until = Summer;
        if (request.Query["filter_entity_id"] != entity || !DateTimeOffset.TryParse(request.Query["end_time"], out var end) || end != until)
            return Results.BadRequest();
        object Reading(DateTimeOffset at, int number) => new
        {
            entity_id = entity, state = "heat", last_updated = at,
            attributes = new { current_temperature = number, temperature_unit = "°C" },
        };
        return Results.Ok(new[] { new[] { Reading(from.AddSeconds(-1), 99), Reading(from, value), Reading(until, 99) } });
    }

    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid id)
    {
        var path = $"connections/{id}/sync";
        Task<HttpResponseMessage> Rename(string expectedEntity, string entity, DateTimeOffset? effectiveAt) =>
            api.PostAsJsonAsync(path, new { action = "rename", entity, expectedEntity, effectiveAt });
        (await Rename(First, Second, Summer)).EnsureSuccessStatusCode();
        if ((await Rename(First, Last, Winter)).StatusCode != HttpStatusCode.Conflict
            || (await Rename(Second, Last, Summer)).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Stale and overlapping source remaps must leave the preceding periods intact.");
        (await Rename(Second, "climate.fixture_interim", Winter)).EnsureSuccessStatusCode();
        (await Rename("climate.fixture_interim", Last, null)).EnsureSuccessStatusCode();
        var status = (await api.GetFromJsonAsync<JsonElement[]>("connections"))!.Single(s => s.GetProperty("id").GetGuid() == id);
        if (status.String("entity") != Last || status.GetProperty("earlierEntities").GetArrayLength() != 2)
            throw new Exception("Source management must show the current entity and each earlier period.");
        (await api.PostAsJsonAsync(path, new { action = "sync-range", from = "2012-10-27", to = "2012-10-29" })).EnsureSuccessStatusCode();
        for (int attempt = 0; attempt < 160; attempt++)
        {
            if (await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM source_windows WHERE source_id=@id AND day BETWEEN '2012-10-27' AND '2012-10-29' AND dataset='history'", new { id }) == 3)
                break;
            await Task.Delay(250);
        }
        var counts = await sql.QueryAsync<int>("SELECT record_count FROM source_windows WHERE source_id=@id AND day BETWEEN '2012-10-27' AND '2012-10-29' AND dataset='history' ORDER BY day", new { id });
        var values = await sql.QueryAsync<double>("SELECT value FROM points WHERE source_id=@id AND day BETWEEN '2012-10-27' AND '2012-10-29' ORDER BY observed_at", new { id });
        if (!counts.SequenceEqual([1, 3, 1]) || !values.SequenceEqual([10, 10, 20, 30, 30]))
            throw new Exception("Historical sync must read only the mapped entity between consecutive change instants and record whole-day coverage.");
        await VerifyStored(sql, id);
    }

    internal static async Task VerifyStored(NpgsqlConnection sql, Guid id)
    {
        var names = await sql.QueryAsync<string>("SELECT entity FROM home_entity_periods WHERE source_id=@id ORDER BY until_at", new { id });
        var origins = await sql.QueryAsync<string>("SELECT DISTINCT payload->>'entity_id' FROM raw_records WHERE source_id=@id AND dataset='history' AND day='2012-10-28'", new { id });
        if (!names.SequenceEqual([First, Second]) || !origins.ToHashSet().SetEquals([First, Second, Last]))
            throw new Exception("Sensor periods and raw evidence must retain their original identities across archive restore.");
    }
}
