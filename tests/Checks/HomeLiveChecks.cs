using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;

static class HomeLiveChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, string protectedKey)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var mock = builder.Build();
        var terminalError = new TaskCompletionSource<Exception>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var sendAfterErase = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connections = 0;
        const string entity = "sensor.live_fixture";
        const long epoch = 1735732800;
        mock.UseWebSockets();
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
                var reply = await socket.ReceiveAsync(buffer.AsMemory(), context.RequestAborted);
                return JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, reply.Count));
            }
            try
            {
                await Send(new { type = "auth_required" });
                var auth = await Receive();
                if (auth.GetProperty("access_token").GetString() != "synthetic-fixture")
                    throw new Exception("Unexpected live fixture credential.");
                await Send(new { type = "auth_ok" });
                var subscription = await Receive();
                if (
                    subscription.GetProperty("type").GetString() != "subscribe_entities"
                    || subscription.GetProperty("entity_ids").EnumerateArray().Single().GetString()
                        != entity
                )
                    throw new Exception(
                        "Live subscription was not limited to the configured entity."
                    );
                await Send(
                    new
                    {
                        type = "result",
                        id = 1,
                        success = true,
                    }
                );
                await Send(
                    new
                    {
                        type = "event",
                        id = 1,
                        @event = new
                        {
                            a = new Dictionary<string, object>
                            {
                                [entity] = new
                                {
                                    s = "18",
                                    lc = epoch,
                                    a = new
                                    {
                                        unit_of_measurement = "°C",
                                        other = "private-fixture-detail",
                                    },
                                },
                                ["person.housemate"] = new
                                {
                                    s = "private-fixture-detail",
                                    lc = epoch,
                                },
                            },
                        },
                    }
                );
                if (Interlocked.Increment(ref connections) == 1)
                {
                    await socket.CloseOutputAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "test reconnect",
                        context.RequestAborted
                    );
                    return;
                }
                async Task Delta(string value, long at) =>
                    await Send(
                        new
                        {
                            type = "event",
                            id = 1,
                            @event = new
                            {
                                c = new Dictionary<string, object>
                                {
                                    [entity] = new Dictionary<string, object>
                                    {
                                        ["+"] = new { s = value, lc = at },
                                    },
                                },
                            },
                        }
                    );
                await Delta("unavailable", epoch + 60);
                await sendAfterErase.Task.WaitAsync(context.RequestAborted);
                await Delta("99", epoch + 120);
                await Delta("21", epoch + 86400);
                await finish.Task.WaitAsync(context.RequestAborted);
            }
            catch (Exception ex) when (!context.RequestAborted.IsCancellationRequested)
            {
                terminalError.TrySetResult(ex);
            }
        });
        await mock.StartAsync();
        var id = Guid.NewGuid();
        var url = mock.Urls.Single();
        try
        {
            await sql.ExecuteAsync(
                """
                INSERT INTO home_account(base_url,secret) VALUES(@url,@protectedKey);
                INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,next_run)
                VALUES(@id,'ha','Live test',@url,'',@entity,60,'2025-01-01','2025-01-01','infinity')
                """,
                new
                {
                    id,
                    url,
                    protectedKey,
                    entity,
                }
            );
            async Task Toggle(string action) =>
                (
                    await api.PostAsJsonAsync("connections/" + id + "/sync", new { action })
                ).EnsureSuccessStatusCode();
            await Toggle("live-on");
            async Task WaitFor(string condition)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
                while (!await sql.ExecuteScalarAsync<bool>(condition, new { id }))
                {
                    if (terminalError.Task.IsCompleted)
                        throw await terminalError.Task;
                    await Task.Delay(100, deadline.Token);
                }
            }
            await WaitFor(
                "SELECT EXISTS(SELECT FROM points WHERE source_id=@id AND state='unavailable' AND value IS NULL AND unit='°C')"
            );
            if (
                connections < 2
                || await sql.ExecuteScalarAsync<int>(
                    "SELECT count(*) FROM points WHERE source_id=@id",
                    new { id }
                ) != 2
            )
                throw new Exception("Live reconnect duplicated a point.");
            if (
                await sql.ExecuteScalarAsync<bool>(
                    "SELECT EXISTS(SELECT FROM raw_records WHERE source_id=@id AND payload::text LIKE '%private-fixture-detail%') OR EXISTS(SELECT FROM source_windows WHERE source_id=@id)",
                    new { id }
                )
            )
                throw new Exception(
                    "Live ingestion retained unrelated data or asserted a historical window."
                );
            (
                await api.PostAsJsonAsync("deletions", new { id, day = "2025-01-01" })
            ).EnsureSuccessStatusCode();
            sendAfterErase.TrySetResult();
            await WaitFor(
                "SELECT EXISTS(SELECT FROM points WHERE source_id=@id AND value=21 AND day='2025-01-02')"
            );
            if (
                await sql.ExecuteScalarAsync<int>(
                    "SELECT count(*) FROM points WHERE source_id=@id",
                    new { id }
                ) != 1
            )
                throw new Exception("Live subscription reintroduced an excluded day.");
            await Toggle("live-off");
            Console.WriteLine(
                "OK entity-scoped WebSocket with a shared credential: reconnect, state deltas, privacy, deduplication and erasures"
            );
        }
        finally
        {
            sendAfterErase.TrySetResult();
            finish.TrySetResult();
            await mock.StopAsync();
            await sql.ExecuteAsync("DELETE FROM home_account WHERE base_url=@url", new { url });
        }
    }
}
