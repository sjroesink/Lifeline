using System.Net.Http.Json;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Dapper;
using Life;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

static class HomeStatisticsChecks
{
    const string Entity = "sensor.statistics_fixture";

    enum Mode
    {
        Pinned,
        OlderMetadata,
        MissingMetadata,
        ChangingDisplay,
        InvalidConversion,
        Empty,
        Unsupported,
        PartialHour,
        Comparison,
        HistoryUnauthorized,
        RemapDuringHistory,
        ExcludeDuringHistory,
    }

    internal static async Task Run(
        HttpClient api,
        NpgsqlConnection sql,
        NpgsqlDataSource db,
        IDataProtectionProvider keys,
        string secret,
        TimeZoneInfo zone
    )
    {
        var day = new DateOnly(2024, 10, 27);
        var start = Database.Midnight(day, zone);
        var end = Database.Midnight(day.AddDays(1), zone);
        var epoch = new DateTimeOffset(start).ToUnixTimeMilliseconds();
        var mode = Mode.Pinned;
        var historyRequests = 0;
        var recorderRequests = 0;
        var sourceId = Guid.NewGuid();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddHttpClient();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var mock = builder.Build();
        mock.UseWebSockets();
        mock.MapGet("/api/history/period/{from}", async (HttpRequest request) =>
        {
            if (request.Query["filter_entity_id"] != Entity) return Results.BadRequest();
            Interlocked.Increment(ref historyRequests);
            if (mode == Mode.HistoryUnauthorized) return Results.Unauthorized();
            if (mode is not (Mode.Comparison or Mode.RemapDuringHistory or Mode.ExcludeDuringHistory))
                return Results.Json(Array.Empty<object>());
            if (mode == Mode.RemapDuringHistory)
                await sql.ExecuteAsync("UPDATE sources SET entity='sensor.replacement_fixture' WHERE id=@sourceId", new { sourceId });
            if (mode == Mode.ExcludeDuringHistory)
                await sql.ExecuteAsync("INSERT INTO excluded_days VALUES(@sourceId,@day)", new { sourceId, day });
            object Row(string entity, int hour, string state, double temperature = 14) => new
            {
                entity_id = entity, state, last_changed = start.AddHours(hour),
                attributes = new { unit_of_measurement = "°C", current_temperature = temperature, private_field = "private fixture" },
            };
            return Results.Json(new[]
            {
                new[] { Row(Entity, -1, "999"), Row(Entity, 0, "20.00", 18.5), Row(Entity, 1, "15"),
                    Row(Entity, 2, "heat"), Row(Entity, 3, "21"), Row(Entity, 3, "22"), Row(Entity, 4, "0"),
                    Row(Entity, 25, "999") },
                new[] { Row("sensor.private_fixture", 1, "999") },
            });
        });
        mock.Map("/api/websocket", async (HttpContext context) =>
        {
            Interlocked.Increment(ref recorderRequests);
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            async Task Send(object data) =>
                await socket.SendAsync(
                    JsonSerializer.SerializeToUtf8Bytes(data).AsMemory(),
                    WebSocketMessageType.Text,
                    true,
                    context.RequestAborted
                );
            async Task<JsonElement> Receive()
            {
                var buffer = new byte[4096];
                var frame = await socket.ReceiveAsync(buffer.AsMemory(), context.RequestAborted);
                return JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, frame.Count));
            }
            await Send(new { type = "auth_required" });
            if ((await Receive()).String("access_token") != "synthetic-fixture")
                throw new Exception("Wrong Recorder fixture credential.");
            await Send(new { type = "auth_ok" });
            var scenario = mode;
            async Task<JsonElement> Command(string expected)
            {
                var command = await Receive();
                if (
                    command.String("type") != expected
                    || command.Child("statistic_ids").EnumerateArray().Single().GetString()
                        != Entity
                )
                    throw new Exception(
                        "Recorder requests must be limited to the selected entity."
                    );
                return command;
            }
            async Task Metadata(string display)
            {
                var command = await Command("recorder/get_statistics_metadata");
                var id = command.Number("id");
                if (scenario == Mode.MissingMetadata)
                    await Send(
                        new
                        {
                            type = "result",
                            id,
                            success = false,
                            error = new { code = "unknown_command" },
                        }
                    );
                else
                    await Send(
                        new
                        {
                            type = "result",
                            id,
                            success = true,
                            result = new object[]
                            {
                                new
                                {
                                    statistic_id = "person.private_fixture",
                                    display_unit_of_measurement = "private",
                                },
                                new
                                {
                                    statistic_id = Entity,
                                    display_unit_of_measurement = display,
                                    statistics_unit_of_measurement = "°C",
                                    unit_class = scenario
                                        is Mode.OlderMetadata
                                            or Mode.ChangingDisplay
                                        ? null
                                        : "temperature",
                                },
                            },
                        }
                    );
            }
            var display = scenario == Mode.Pinned ? "°F" : "°C";
            await Metadata(display);
            var query = await Command("recorder/statistics_during_period");
            if (
                query.Instant("start_time") != start
                || query.Instant("end_time") != (scenario == Mode.PartialHour ? start.AddHours(3.5) : end)
                || query.String("period") != "hour"
            )
                throw new Exception("Hourly imports must follow the actual local calendar day.");
            if (
                scenario is Mode.Pinned or Mode.InvalidConversion
                && query.Child("units").String("temperature") != display
            )
                throw new Exception("Recorder must receive the explicit display unit.");
            if (scenario == Mode.InvalidConversion)
            {
                await Send(
                    new
                    {
                        type = "result",
                        id = query.Number("id"),
                        success = false,
                        error = new { code = "invalid_format" },
                    }
                );
                query = await Command("recorder/statistics_during_period");
                if (query.Child("units").ValueKind != JsonValueKind.Undefined)
                    throw new Exception(
                        "The compatibility retry must omit the rejected unit conversion."
                    );
            }
            if (scenario == Mode.Unsupported)
            {
                await Send(
                    new
                    {
                        type = "result",
                        id = query.Number("id"),
                        success = false,
                        error = new { code = "unknown_command" },
                    }
                );
                return;
            }
            var rows = new Dictionary<string, object>
            {
                ["sensor.private_fixture"] = new[] { new { mean = 999 } },
            };
            if (scenario != Mode.Empty)
            {
                var hour =
                    scenario == Mode.Pinned ? 2
                    : scenario == Mode.MissingMetadata ? 4
                    : 3;
                rows[Entity] = new object[]
                {
                    new
                    {
                        start = epoch + hour * 3600000,
                        mean = display == "°F" ? 68 : 20,
                        min = 15,
                        max = 72,
                        sum = (double?)null,
                    },
                    new { start = epoch + 25 * 3600000, mean = 800 },
                };
            }
            await Send(
                new
                {
                    type = "result",
                    id = query.Number("id"),
                    success = true,
                    result = rows,
                }
            );
            if (scenario is Mode.OlderMetadata or Mode.InvalidConversion or Mode.ChangingDisplay)
                await Metadata(scenario == Mode.ChangingDisplay ? "°F" : display);
        });
        await mock.StartAsync();
        var source = new SourceRow(sourceId, "ha", mock.Urls.Single(), secret, Entity, 30, 0);
        await sql.ExecuteAsync(
            """
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,paused)
            VALUES(@id,'ha','Recorder fixture',@baseUrl,@secret,@entity,30,@day,@day,true)
            """,
            new
            {
                source.Id,
                source.BaseUrl,
                secret,
                entity = Entity,
                day,
            }
        );
        var reader = new SourceReader(
            mock.Services.GetRequiredService<IHttpClientFactory>(),
            keys,
            zone
        );
        foreach (
            var scenario in new[]
            {
                Mode.Pinned,
                Mode.Pinned,
                Mode.OlderMetadata,
                Mode.InvalidConversion,
                Mode.ChangingDisplay,
                Mode.OlderMetadata,
                Mode.MissingMetadata,
                Mode.Empty,
                Mode.Unsupported,
            }
        )
        {
            mode = scenario;
            var batches = await reader.Fetch(source, day, default);
            var batch = batches.Single(b => b.Dataset != "history");
            if (scenario is Mode.Empty or Mode.Unsupported)
            {
                if (
                    batch.Points.Count != 0
                    || batch.Dataset != (scenario == Mode.Empty ? "hourly" : "hourly-unsupported")
                )
                    throw new Exception(
                        "Empty and unsupported Recorder windows must remain distinguishable."
                    );
            }
            else
            {
                var expected = scenario switch
                {
                    Mode.Pinned => "°F",
                    Mode.MissingMetadata or Mode.ChangingDisplay => "",
                    _ => "°C",
                };
                if (
                    batch.Points.Count != 3
                    || batch.Points.Any(p => p.Unit != expected)
                    || batch.Raw.GetRawText().Contains("private_fixture")
                    || batch.Raw.Child("rows").GetArrayLength() != 1
                    || batch.Raw.String("unit") != expected
                )
                    throw new Exception(
                        "Hourly import must retain only selected data and verified units."
                    );
                await using var tx = await sql.BeginTransactionAsync();
                await SyncWorker.Store(sql, tx, source, day, batch);
                await tx.CommitAsync();
            }
        }
        var path = $"series/{source.Id}/points?metric=environment.hour.mean&day=2024-10-27";
        foreach (var unit in new[] { "°C", "°F", "" })
        {
            var points = await api.GetFromJsonAsync<JsonElement>(
                path + "&unit=" + Uri.EscapeDataString(unit)
            );
            if (
                points.GetArrayLength() != 1
                || points[0].String("unit") != unit
                || points[0].Number("value") != (unit == "°F" ? 68 : 20)
            )
                throw new Exception(
                    "A selected series must contain only the requested unit, including a missing unit."
                );
        }
        mode = Mode.PartialHour;
        var partial = await HomeStatistics.Read(source, "synthetic-fixture", start, start.AddHours(3.5), default);
        if (partial.Points.Count != 0 || partial.Raw.Child("rows").GetArrayLength() != 0)
            throw new Exception("An hourly aggregate crossing an entity change must remain outside the stored and normalized evidence.");
        if ((await api.GetFromJsonAsync<JsonElement>(path)).GetArrayLength() != 3)
            throw new Exception(
                "Unfiltered series must retain distinct instants across the autumn clock change."
            );
        Console.WriteLine(
            "OK scoped Recorder fallback, display-unit conversion, missing metadata, replay and unit-filtered series across DST"
        );
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
                (@id,'history',@day,'environment',@start,20,'20','°C'),
                (@id,'history',@day,'environment',@start+interval '1 hour',15,'15','°F'),
                (@id,'history',@day,'environment',@start+interval '2 hours',null,'heat','°C'),
                (@id,'history',@day,'environment',@start+interval '5 hours',19,'19','°C'),
                (@id,'history',@day,'environment',@start+interval '25 hours',999,'999','°C')
            """, new { source.Id, day, start });
        async Task<HomeComparisonReport> Compare()
        {
            using var reply = await api.PostAsJsonAsync($"connections/{source.Id}/coverage/home-assistant/compare", new HomeComparisonRequest(day));
            if (reply.Headers.CacheControl?.NoStore != true)
                throw new Exception("A source comparison must not be cached.");
            var json = await reply.EnsureSuccessStatusCode().Content.ReadAsStringAsync();
            if (json.Contains("private fixture") || json.Contains("private_fixture") || json.Contains("synthetic-fixture"))
                throw new Exception("A source comparison leaked an unmapped field, another entity or a credential.");
            return JsonSerializer.Deserialize<HomeComparisonReport>(json, Database.Json)!;
        }
        Task<string?> Snapshot() => sql.ExecuteScalarAsync<string>("""
            SELECT jsonb_build_array(
                (SELECT jsonb_agg(p ORDER BY dataset,day,metric,observed_at) FROM points p WHERE source_id=@id),
                (SELECT jsonb_agg(r ORDER BY dataset,day,hash) FROM raw_records r WHERE source_id=@id),
                (SELECT jsonb_agg(w ORDER BY dataset,day) FROM source_windows w WHERE source_id=@id),
                (SELECT jsonb_agg(j ORDER BY day) FROM sync_jobs j WHERE source_id=@id),
                (SELECT to_jsonb(s) FROM sources s WHERE id=@id))::text
            """, new { source.Id });
        var beforeComparison = await Snapshot();
        mode = Mode.Comparison;
        using (var anonymous = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = api.BaseAddress })
        {
            anonymous.DefaultRequestHeaders.Add("X-Life-Request", "1");
            var requestsBefore = historyRequests;
            using var refused = await anonymous.PostAsJsonAsync($"connections/{source.Id}/coverage/home-assistant/compare", new HomeComparisonRequest(day));
            if (refused.StatusCode != HttpStatusCode.Unauthorized || historyRequests != requestsBefore)
                throw new Exception("Only an owner session can start a Home Assistant comparison.");
        }
        var comparison = await Compare();
        if (comparison.History is not { Status: "available", Retained: 4, FromSource: 5, Matching: 2, Different: 1,
                OnlyRetained: 1, OnlySource: 1, Ambiguous: 1 } ||
            comparison.Recorder is not { Status: "available", Matching: 3, OnlyRetained: 6 } ||
            comparison.History.Samples.Single(x => x.Status == "different") is not
                { Retained: { Unit: "°F", Value: 15 }, FromSource: { Unit: "°C", Value: 15 } })
            throw new Exception("The comparison must identify values, unit changes, missing sides and conflicting source values at exact instants.");
        mode = Mode.HistoryUnauthorized;
        var denied = await Compare();
        if (denied.History is not { Status: "authentication", Retained: 4, Matching: null } || denied.Recorder?.Status != "available" ||
            await Snapshot() != beforeComparison)
            throw new Exception("A failed history request must leave Recorder evidence usable without changing the source, points or jobs.");

        mode = Mode.Comparison;
        await sql.ExecuteAsync("""
            INSERT INTO home_attributes(source_id,attribute_name,fixed_unit) VALUES(@id,'current_temperature','°C')
            """, new { source.Id });
        var recorderBefore = recorderRequests;
        var attribute = await Compare();
        if (recorderRequests != recorderBefore || attribute.Recorder?.Status != "unsupported" ||
            !attribute.History!.Samples.Any(x => x.FromSource?.Value == 18.5))
            throw new Exception("Attribute comparison uses the selected measurement and must not request state-level Recorder aggregates.");
        mode = Mode.RemapDuringHistory;
        using (var stale = await api.PostAsJsonAsync($"connections/{source.Id}/coverage/home-assistant/compare", new HomeComparisonRequest(day)))
            if (stale.StatusCode != HttpStatusCode.Conflict)
                throw new Exception("Readings for an entity remapped during the probe must not be presented as the current comparison.");
        await sql.ExecuteAsync("UPDATE sources SET entity=@entity WHERE id=@id", new { source.Id, entity = Entity });
        mode = Mode.ExcludeDuringHistory;
        if (await Compare() is not { Excluded: true, History: null, Recorder: null })
            throw new Exception("A comparison must discard readings when its day was erased during upstream retrieval.");
        var historyBefore = historyRequests;
        if (!(await Compare()).Excluded || historyRequests != historyBefore)
            throw new Exception("An excluded day must not be queried again.");
        await sql.ExecuteAsync("DELETE FROM excluded_days WHERE source_id=@id AND day=@day; DELETE FROM home_attributes WHERE source_id=@id", new { source.Id, day });
        Console.WriteLine("OK read-only Home Assistant comparison, units, conflicting samples, independent Recorder status and concurrent exclusions");

        await sql.ExecuteAsync(
            """
            INSERT INTO source_windows(source_id,dataset,day,record_count)
            SELECT @id,'hourly',@day::date-i,1 FROM generate_series(1,3) i;
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @id,'hourly',@day::date-i,'environment.hour.mean',(@day::date-i)::timestamp,20,'' FROM generate_series(1,3) i;
            INSERT INTO raw_records(source_id,dataset,day,hash,payload)
            SELECT @id,'hourly',@day::date-i,'fixture','[{"mean":20}]'::jsonb FROM generate_series(1,3) i;
            INSERT INTO sync_jobs(source_id,day,due_at,last_error) VALUES(@id,@day::date-1,'infinity',NULL),(@id,@day::date-2,'infinity','test');
            INSERT INTO excluded_days VALUES(@id,@day::date-3);
            DELETE FROM migrations WHERE name LIKE '%.016.sql';
            """,
            new { source.Id, day }
        );
        await Database.Initialize(db);
        if (
            !await sql.ExecuteScalarAsync<bool>(
                """
                SELECT (SELECT paused FROM sources WHERE id=@id) AND count(*)=2
                    AND count(*) FILTER(WHERE day=@day::date-1 AND due_at<=now())=1
                    AND count(*) FILTER(WHERE day=@day::date-2 AND due_at='infinity' AND last_error='test')=1
                FROM sync_jobs WHERE source_id=@id
                """,
                new { source.Id, day }
            )
        )
            throw new Exception(
                "The upgrade must queue legacy hourly data and preserve exclusions, retry delays and pauses."
            );
        Console.WriteLine(
            "OK Recorder upgrade schedules legacy windows and preserves source restrictions"
        );
    }
}
