using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

sealed record ScreenInterval(Guid Id, long StartMs, long EndMs, [property: JsonRequired] bool Interactive);
sealed record ScreenBatch(Guid RequestId, string InstallationKey, ScreenInterval[] Intervals);
sealed record ScreenOption(Guid Id, string? Label);
sealed record ScreenNight(DateOnly Day, DateTime? SleepStart, double? Score, bool Ambiguous, long? CoveredMs, long? InteractiveMs);
sealed record ScreenReport(ScreenOption[] Devices, ScreenOption[] Sources, Guid? Device, ScreenNight[] Nights, int UsableNights);

static class ScreenTime
{
    public static void Map(RouteGroupBuilder owner, RouteGroupBuilder mobile)
    {
        mobile.MapPost("/screen/batch", Upload).WithMetadata(new RequestSizeLimitAttribute(65536));
        owner.MapPost("/screen/erase", Erase).Produces(204);
        owner.MapGet("/analyses/screen-before-sleep", Report);
    }

    static async Task<ScreenReport> Report(DateOnly end, int days, Guid? device, Guid? source, NpgsqlDataSource db, CancellationToken ct)
    {
        var from = JournalAnalyses.RangeStart(end, days);
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var devices = (await c.QueryAsync<ScreenOption>(new CommandDefinition("""
            SELECT s.device_id AS Id,d.label FROM (
                SELECT DISTINCT ON (device_id) device_id,accepted_by FROM screen_intervals ORDER BY device_id,ingested_at DESC,id
            ) s LEFT JOIN mobile_devices d ON d.id=s.accepted_by ORDER BY d.label,s.device_id
            """, transaction: tx, cancellationToken: ct))).ToArray();
        var sources = (await c.QueryAsync<ScreenOption>(new CommandDefinition("""
            SELECT s.id,s.label FROM sources s WHERE kind IN ('garmin','garmin-file')
                AND EXISTS (SELECT FROM nights n WHERE n.source_id=s.id AND day BETWEEN @from AND @end)
            ORDER BY s.label,s.id
            """, new { from, end }, tx, cancellationToken: ct))).ToArray();
        device ??= devices.Length == 1 ? devices[0].Id : null;
        var nights = (await c.QueryAsync<ScreenNight>(new CommandDefinition("""
            WITH night AS (
                SELECT day,count(DISTINCT (start_at,score))>1 ambiguous,min(start_at) start_at,min(score) score
                FROM effective_nights JOIN sources s ON s.id=source_id WHERE s.kind IN ('garmin','garmin-file')
                AND day BETWEEN @from AND @end AND (CAST(@source AS uuid) IS NULL OR source_id=@source) GROUP BY day
            ), windows AS (
                SELECT @from::date+i AS day,coalesce(n.ambiguous,false) ambiguous,
                    CASE WHEN NOT n.ambiguous THEN n.start_at END sleep_start,
                    CASE WHEN NOT n.ambiguous THEN n.score END score,
                    CASE WHEN NOT n.ambiguous THEN floor(extract(epoch FROM n.start_at)*1000)::bigint END hi
                FROM generate_series(0,@end::date-@from::date) i LEFT JOIN night n ON n.day=@from::date+i
            )
            SELECT w.day,w.sleep_start AS SleepStart,w.score,w.ambiguous,
                CASE WHEN w.hi IS NOT NULL AND CAST(@device AS uuid) IS NOT NULL THEN duration.covered END AS CoveredMs,
                CASE WHEN duration.covered=3600000 THEN duration.interactive END AS InteractiveMs
            FROM windows w
            CROSS JOIN LATERAL (
                SELECT coalesce(range_agg(r) FILTER (WHERE interactive),'{}'::int8multirange) active,
                    coalesce(range_agg(r) FILTER (WHERE NOT interactive),'{}'::int8multirange) idle
                FROM (
                    SELECT interactive,int8range(greatest(start_ms,w.hi-3600000),least(end_ms,w.hi),'[)') r
                    FROM screen_intervals WHERE device_id=@device AND start_ms<w.hi AND end_ms>w.hi-3600000
                        AND start_ms>=w.hi-3600000-86400000
                ) bounded
            ) spans
            CROSS JOIN LATERAL (
                SELECT (SELECT coalesce(sum(upper(r)-lower(r)),0)::bigint FROM unnest((active+idle)-(active*idle)) r) covered,
                    (SELECT coalesce(sum(upper(r)-lower(r)),0)::bigint FROM unnest(active-idle) r) interactive
            ) duration ORDER BY w.day DESC
            """, new { from, end, device, source }, tx, cancellationToken: ct))).ToArray();
        await tx.CommitAsync(ct);
        return new(devices, sources, device, nights, nights.Count(n => n.InteractiveMs.HasValue && n.Score.HasValue));
    }

    static async Task<IResult> Upload(ScreenBatch batch, HttpContext context, NpgsqlDataSource db)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        if (await MobileDevices.PairedId(context, c, tx) is not Guid sender) return Results.Unauthorized();
        var device = MobileDevices.InstallationId(batch.InstallationKey);
        if (batch.RequestId == Guid.Empty || batch.Intervals is not { Length: > 0 and <= 128 } ||
            batch.Intervals.Any(i => i == null || i.Id == Guid.Empty || i.StartMs <= 0 ||
                i.EndMs > 253402300799999 || i.EndMs <= i.StartMs || i.EndMs - i.StartMs > 86_400_000) ||
            batch.Intervals.Select(i => i.Id).Distinct().Count() != batch.Intervals.Length)
            throw new ArgumentException("Provide up to 128 distinct, closed screen intervals of at most 24 hours.");
        var rows = batch.Intervals.Select(i => new { id = i.Id, start_ms = i.StartMs, end_ms = i.EndMs, i.Interactive });
        var payload = JsonSerializer.Serialize(rows, Database.Json);
        await RouteTracks.Lock(c, tx);
        var exceptions = (await c.QueryAsync<(Guid Id, string State)>("""
            WITH incoming AS (SELECT * FROM jsonb_to_recordset(CAST(@payload AS jsonb))
                AS i(id uuid,start_ms bigint,end_ms bigint,interactive boolean)),
            classified AS (
                SELECT i.*, CASE
                    WHEN EXISTS (SELECT FROM erased_screen_periods e WHERE e.start_ms<i.end_ms AND e.end_ms>i.start_ms) THEN 'erased'
                    WHEN s.id IS NULL THEN 'new'
                    WHEN (s.start_ms,s.end_ms,s.interactive)=(i.start_ms,i.end_ms,i.interactive) THEN 'stored'
                    ELSE 'conflict' END AS state
                FROM incoming i LEFT JOIN screen_intervals s ON s.id=i.id AND s.device_id=@device
            ), saved AS (
                INSERT INTO screen_intervals(device_id,id,start_ms,end_ms,interactive,accepted_by,ingested_at)
                SELECT @device,id,start_ms,end_ms,interactive,@sender,now() FROM classified WHERE state='new'
            ) SELECT id,state FROM classified WHERE state IN ('erased','conflict')
            """, new { device, sender, payload }, tx)).ToList();
        await tx.CommitAsync();
        return Results.Ok(new { batch.RequestId, erased = exceptions.Where(x => x.State == "erased").Select(x => x.Id),
            conflicts = exceptions.Where(x => x.State == "conflict").Select(x => x.Id) });
    }

    static async Task<IResult> Erase(RoutePeriod period, TimeZoneInfo zone, NpgsqlDataSource db, Privacy privacy)
    {
        var (start, end) = RouteTracks.Bounds(period.From, period.To, zone);
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        await RouteTracks.Lock(c, tx);
        var existing = await c.QuerySingleOrDefaultAsync<Guid?>(
            "SELECT id FROM erased_screen_periods WHERE start_ms=@start AND end_ms=@end", new { start, end }, tx);
        var marker = new Erasure(existing ?? Guid.NewGuid(), null, "screen", start, end);
        await privacy.Record(marker);
        await Privacy.Apply(c, tx, marker);
        await tx.CommitAsync();
        return Results.NoContent();
    }
}
