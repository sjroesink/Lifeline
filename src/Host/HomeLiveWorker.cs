using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace Life;

sealed class HomeLiveWorker(
    NpgsqlDataSource db,
    IDataProtectionProvider keys,
    TimeZoneInfo zone,
    ILogger<HomeLiveWorker> log
) : BackgroundService
{
    record Listener(SourceRow Source, CancellationTokenSource Stop, Task Task);

    readonly Dictionary<Guid, Listener> listeners = [];
    const string Current =
        $"id=@id AND kind='ha' AND live_enabled AND NOT paused AND {HomeAccount.EffectiveSecret}=@secret AND entity=@entity AND base_url=@baseUrl";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var c = await db.OpenConnectionAsync(ct);
                    var desired = (
                        await c.QueryAsync<SourceRow>(
                            $"""
                            SELECT id,kind,base_url AS BaseUrl,{HomeAccount.EffectiveSecret} AS secret,entity,0 AS IntervalMinutes,0 AS Failures,
                                   h.attribute_name AS Attribute,h.unit_attribute AS UnitAttribute,h.fixed_unit AS FixedUnit
                            FROM sources s LEFT JOIN home_attributes h ON h.source_id=s.id WHERE kind='ha' AND live_enabled AND NOT paused
                            """
                        )
                    ).ToDictionary(s => s.Id);
                    foreach (var (id, listener) in listeners.ToArray())
                    {
                        if (
                            desired.GetValueOrDefault(id) == listener.Source
                            && !listener.Task.IsCompleted
                        )
                            continue;
                        await Stop(listener);
                        listeners.Remove(id);
                    }
                    foreach (var (id, source) in desired)
                    {
                        if (listeners.ContainsKey(id))
                            continue;
                        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        listeners.Add(id, new(source, stop, Listen(source, stop.Token)));
                    }
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning("Live subscription supervisor: {Class}", e.GetType().Name);
                }
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
        finally
        {
            await Task.WhenAll(listeners.Values.Select(Stop));
        }
    }

    async Task Stop(Listener listener)
    {
        await listener.Stop.CancelAsync();
        try
        {
            await listener.Task;
        }
        catch (OperationCanceledException) when (listener.Stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            log.LogWarning("Live subscription stopped: {Class}", e.GetType().Name);
        }
        finally
        {
            listener.Stop.Dispose();
        }
    }

    async Task Listen(SourceRow source, CancellationToken ct)
    {
        var retry = 5;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Status("connecting");
                if (source.Secret.Length == 0) throw new SourceProblem("Save the Home Assistant access token first.", auth: true);
                var key = keys.CreateProtector("source-credentials").Unprotect(source.Secret);
                using var channel = await HomeSocket.Connect(source.BaseUrl, key, ct);
                using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    handshake.CancelAfter(TimeSpan.FromSeconds(25));
                    await channel.Send(
                        new
                        {
                            id = 1,
                            type = "subscribe_entities",
                            entity_ids = new[] { source.Entity },
                        },
                        handshake.Token
                    );
                    var reply = await channel.Receive(handshake.Token);
                    if (
                        reply.String("type") != "result"
                        || reply.Number("id") != 1
                        || reply.Child("success").ValueKind != JsonValueKind.True
                    )
                        throw new SourceProblem("Home Assistant rejected the entity subscription.");
                }
                await Status("connected");
                var state = new HomeLiveState(source);
                while (!ct.IsCancellationRequested)
                {
                    var message = await channel.Receive(ct);
                    if (message.String("type") != "event" || message.Number("id") != 1)
                        continue;
                    var batch = state.Read(message.Child("event"), DateTime.UtcNow);
                    if (batch != null)
                        await Persist(source, batch, ct);
                    retry = 5;
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                await Status(
                    e is SourceProblem { Authentication: true } ? "credentials" : "retrying"
                );
                await Task.Delay(TimeSpan.FromSeconds(retry), ct);
                retry = Math.Min(retry * 2, 300);
            }
        }
        async Task Status(string status)
        {
            await using var c = await db.OpenConnectionAsync(ct);
            var args = new DynamicParameters(source);
            args.Add("status", status);
            await c.ExecuteAsync("UPDATE sources s SET live_status=@status WHERE " + Current, args);
        }
    }

    async Task Persist(SourceRow source, Batch batch, CancellationToken ct)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(batch.Points[0].At, zone));
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var args = new DynamicParameters(source);
        args.Add("day", day);
        args.Add("observed", batch.Points[0].At);
        if (
            await c.QuerySingleOrDefaultAsync<Guid?>(
                "SELECT id FROM sources s WHERE " + Current + " AND start_day<=@day FOR UPDATE",
                args,
                tx
            ) == null
        )
            return;
        if (
            await c.ExecuteScalarAsync<bool>(
                """
                SELECT EXISTS(SELECT FROM excluded_days WHERE source_id=@id AND day=@day)
                    OR EXISTS(SELECT FROM home_entity_periods WHERE source_id=@id AND until_at>@observed)
                """,
                args,
                tx
            )
        )
            return;
        // A live state is a point. Only a historical import can assert coverage for the day.
        await SyncWorker.Store(c, tx, source, day, batch, completeWindow: false);
        await c.ExecuteAsync("UPDATE sources SET live_received_at=now() WHERE id=@id", args, tx);
        await tx.CommitAsync(ct);
    }
}

sealed class HomeLiveState(SourceRow source)
{
    string? state;
    readonly Dictionary<string, JsonElement> attributes = new(StringComparer.Ordinal);
    readonly string entity = source.Entity;
    readonly string? unitKey = source.Attribute == null ? "unit_of_measurement" : source.UnitAttribute;

    internal Batch? Read(JsonElement update, DateTime received)
    {
        var added = update.Child("a").Child(entity);
        var changed = update.Child("c").Child(entity);
        var delta = changed.Child("+");
        var removed = update.Child("r");
        DateTime observed;
        if (
            removed.ValueKind == JsonValueKind.Array
            && removed
                .EnumerateArray()
                .Any(id => id.ValueKind == JsonValueKind.String && id.GetString() == entity)
        )
        {
            state = "unavailable";
            attributes.Clear();
            observed = received;
        }
        else
        {
            var full = added.ValueKind == JsonValueKind.Object;
            if (!full && (changed.ValueKind != JsonValueKind.Object || state == null))
                return null;
            var value = full ? added : delta;
            state = value.String("s") ?? (full ? null : state);
            if (state == null)
                return null;
            var removedAttributes = changed.Child("-").Child("a");
            if (full) attributes.Clear();
            if (removedAttributes.ValueKind == JsonValueKind.Array)
                foreach (var removedKey in removedAttributes.EnumerateArray())
                    if (removedKey.ValueKind == JsonValueKind.String)
                        attributes.Remove(removedKey.GetString()!);
            Keep(source.Attribute, numeric: true);
            Keep(unitKey, numeric: false);
            void Keep(string? key, bool numeric)
            {
                if (key == null) return;
                var field = value.Child("a").Child(key);
                if (field.ValueKind == JsonValueKind.Undefined) return;
                if (numeric ? HomeFields.NumericText(field) != null : field.ValueKind == JsonValueKind.String)
                    attributes[key] = field.Clone();
                else
                    attributes.Remove(key);
            }
            var epoch = value.Number("lu") ?? value.Number("lc");
            if (epoch is not >= 0 or > 253402300799)
                return null;
            observed = DateTime.UnixEpoch.AddTicks((long)Math.Round(epoch.Value * 1_000_000) * 10);
        }
        var selected = new
        {
            entity_id = entity,
            state,
            last_updated = observed,
            attributes,
        };
        return SourceReader.ParseHome(
            JsonSerializer.SerializeToElement(new[] { new[] { selected } }),
            source
        );
    }
}
