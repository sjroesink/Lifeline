using System.Net.Http.Json;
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
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddHttpClient();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var mock = builder.Build();
        mock.UseWebSockets();
        mock.MapGet("/api/history/period/{from}", (HttpRequest request) =>
            request.Query["filter_entity_id"] == Entity
                ? Results.Json(Array.Empty<object>())
                : Results.BadRequest()
        );
        mock.Map("/api/websocket", async (HttpContext context) =>
        {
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
        var source = new SourceRow(Guid.NewGuid(), "ha", mock.Urls.Single(), secret, Entity, 30, 0);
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
