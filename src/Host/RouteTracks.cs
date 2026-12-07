using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

sealed record RouteSample(Guid Id, Guid SessionId, long ObservedAt, long ReceivedAt, long ElapsedNanos,
    [property: JsonRequired] double Latitude, [property: JsonRequired] double Longitude, float? AccuracyMeters,
    string Provider, [property: JsonRequired] bool PrecisePermission, string Profile, int IntervalSeconds,
    [property: JsonRequired] bool GapBefore, string Zone, [property: JsonRequired] bool Mock);
sealed record RouteBatch(Guid RequestId, string InstallationKey, RouteSample[] Points);
sealed record RoutePeriod(DateOnly From, DateOnly To);
sealed record RouteTotals(long Points, long Sessions, string Zone);
sealed record RouteExclusion(Guid Id, long StartMs, long EndMs);

static class RouteTracks
{
    internal const string TrackGap = $"""
        (gap_before OR previous IS NULL OR observed_ms<=previous OR elapsed_nanos<=previous_elapsed
            OR (NOT {GpxRouteImport.Imported} AND (
                abs(observed_ms-previous-(elapsed_nanos-previous_elapsed)/1000000)>5000
                OR observed_ms-previous>(greatest(previous_interval,interval_seconds)*2+30)*1000
            )) OR EXISTS (
                SELECT FROM erased_route_periods e WHERE e.start_ms<observed_ms AND e.end_ms>previous
            ))
        """;

    public static void Map(RouteGroupBuilder owner, RouteGroupBuilder mobile)
    {
        mobile.MapPost("/routes/batch", Upload).WithMetadata(new RequestSizeLimitAttribute(131072));
        mobile.MapGet("/routes/exclusions", Exclusions);
        owner.MapGet("/routes/summary", Summary).Produces<RouteTotals>();
        owner.MapGet("/routes/gpx", Gpx).WithBinaryDownload("application/gpx+xml");
        owner.MapPost("/routes/erase", Erase).Produces(204);
        GpxRouteImport.Map(owner);
    }

    // Location writes take this lock before inspecting exclusion windows.
    internal static Task Lock(NpgsqlConnection c, NpgsqlTransaction tx) =>
        c.ExecuteAsync("SELECT pg_advisory_xact_lock(741304,21)", transaction: tx);

    internal static (long Start, long End) Bounds(DateOnly from, DateOnly to, TimeZoneInfo zone)
    {
        if (from > to || from.Year < 1970 || to.Year > 9998)
            throw new ArgumentException("Choose an ordered range of local dates.");
        return (new DateTimeOffset(Database.Midnight(from, zone)).ToUnixTimeMilliseconds(),
            new DateTimeOffset(Database.Midnight(to.AddDays(1), zone)).ToUnixTimeMilliseconds());
    }

    static async Task<IResult> Upload(RouteBatch batch, HttpContext context, NpgsqlDataSource db)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        var sender = await MobileDevices.PairedId(context, c, tx);
        if (sender == null) return Results.Unauthorized();
        if (batch.RequestId == Guid.Empty || batch.Points is not { Length: > 0 and <= 128 } ||
            batch.Points.Any(p => p == null) || batch.Points.Select(p => p.Id).Distinct().Count() != batch.Points.Length)
            throw new ArgumentException("Provide an installation key and up to 128 distinct route points.");
        var device = MobileDevices.InstallationId(batch.InstallationKey);
        var now = DateTime.UtcNow;
        var rows = batch.Points.Select(p =>
        {
            if (p.Id == Guid.Empty || p.SessionId == Guid.Empty || p.ObservedAt is < 1 or > 253402300799999 ||
                p.ReceivedAt is < 1 or > 253402300799999 || p.ElapsedNanos <= 0 ||
                !double.IsFinite(p.Latitude) || p.Latitude is < -90 or > 90 || !double.IsFinite(p.Longitude) ||
                p.Longitude is < -180 or > 180 || p.AccuracyMeters is float a && (!float.IsFinite(a) || a < 0) ||
                p.Profile is not ("MOVING" or "BALANCED" or "STATIONARY" or "SAVER") || p.IntervalSeconds is < 1 or > 7200 ||
                string.IsNullOrWhiteSpace(p.Provider) || p.Provider.Length > 100 || string.IsNullOrWhiteSpace(p.Zone) || p.Zone.Length > 100)
                throw new ArgumentException("Invalid route sample.");
            return new { device_id = device, id = p.Id, session_id = p.SessionId, observed_ms = p.ObservedAt,
                received_ms = p.ReceivedAt, elapsed_nanos = p.ElapsedNanos, latitude = p.Latitude, longitude = p.Longitude,
                accuracy_meters = p.AccuracyMeters, provider = p.Provider, precise_permission = p.PrecisePermission,
                profile = p.Profile, interval_seconds = p.IntervalSeconds, gap_before = p.GapBefore, zone = p.Zone,
                mock = p.Mock, accepted_by = sender, ingested_at = now };
        });
        var payload = JsonSerializer.Serialize(rows);
        await Lock(c, tx);
        var exceptions = (await c.QueryAsync<(Guid Id, string State)>("""
            WITH incoming AS (SELECT * FROM jsonb_populate_recordset(NULL::route_points, CAST(@payload AS jsonb))),
            classified AS (
              SELECT p, CASE
                WHEN EXISTS (SELECT FROM erased_route_periods e WHERE p.observed_ms>=e.start_ms AND p.observed_ms<e.end_ms) THEN 'erased'
                WHEN r.id IS NULL THEN 'new'
                WHEN (to_jsonb(r)-'ingested_at'-'accepted_by')=(to_jsonb(p)-'ingested_at'-'accepted_by') THEN 'stored'
                ELSE 'conflict' END AS state
              FROM incoming p LEFT JOIN route_points r USING (device_id,id)
            ), saved AS (INSERT INTO route_points SELECT (p).* FROM classified WHERE state='new')
            SELECT (p).id,state FROM classified WHERE state IN ('erased','conflict')
            """, new { payload }, tx)).ToList();
        await tx.CommitAsync();
        return Results.Ok(new { batch.RequestId, erased = exceptions.Where(p => p.State == "erased").Select(p => p.Id),
            conflicts = exceptions.Where(p => p.State == "conflict").Select(p => p.Id) });
    }

    static async Task<IResult> Exclusions(Guid? after, HttpContext context, NpgsqlDataSource db)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        if (await MobileDevices.PairedId(context, c, tx) == null) return Results.Unauthorized();
        var periods = (await c.QueryAsync<RouteExclusion>("""
            SELECT id,start_ms AS StartMs,end_ms AS EndMs FROM erased_route_periods
            WHERE CAST(@after AS uuid) IS NULL OR id>@after ORDER BY id LIMIT 100
            """, new { after }, tx)).ToList();
        await tx.CommitAsync();
        return Results.Ok(new { periods });
    }

    static async Task<RouteTotals> Summary(DateOnly from, DateOnly to, TimeZoneInfo zone, NpgsqlDataSource db)
    {
        var (start, end) = Bounds(from, to, zone);
        await using var c = await db.OpenConnectionAsync();
        var totals = await c.QuerySingleAsync<(long Points, long Sessions)>("""
            SELECT count(*), count(DISTINCT (device_id,session_id)) FROM route_points WHERE observed_ms>=@start AND observed_ms<@end
            """, new { start, end });
        return new(totals.Points, totals.Sessions, zone.Id);
    }

    static async Task<IResult> Erase(RoutePeriod period, TimeZoneInfo zone, NpgsqlDataSource db, Privacy privacy)
    {
        var (start, end) = Bounds(period.From, period.To, zone);
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        await Lock(c, tx);
        var existing = await c.QuerySingleOrDefaultAsync<Guid?>(
            "SELECT id FROM erased_route_periods WHERE start_ms=@start AND end_ms=@end", new { start, end }, tx);
        var marker = new Erasure(existing ?? Guid.NewGuid(), null, "route", start, end);
        await privacy.Record(marker);
        // A copy in an older backup can have a different time range. Keep the affected IDs as well as the period.
        var manual = await c.QueryAsync<(Guid Id, string Kind)>($"""
            SELECT id, '{ManualLocationVisits.ErasureKind}' FROM {ManualLocationVisits.Table}
                WHERE {ManualLocationVisits.Range} && int8range(@start,@end,'[)')
            UNION ALL
            SELECT id, '{ManualLocationTrips.ErasureKind}' FROM {ManualLocationTrips.Table}
                WHERE {ManualLocationTrips.Range} && int8range(@start,@end,'[)')
            """, new { start, end }, tx);
        foreach (var (id, kind) in manual) await privacy.Record(new Erasure(id, null, kind));
        await Privacy.Apply(c, tx, marker);
        await tx.CommitAsync();
        return Results.NoContent();
    }

    static IResult Gpx(DateOnly from, DateOnly to, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct)
    {
        var (start, end) = Bounds(from, to, zone);
        return Results.Stream(async stream =>
        {
            await using var c = await db.OpenConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand($"""
                WITH selected AS (
                    SELECT *,lag(observed_ms) OVER route_order AS previous,lag(mock) OVER route_order AS previous_mock,
                        lag(interval_seconds) OVER route_order AS previous_interval,lag(elapsed_nanos) OVER route_order AS previous_elapsed
                    FROM route_points WHERE observed_ms>=@start AND observed_ms<@end
                    WINDOW route_order AS (PARTITION BY device_id,session_id ORDER BY elapsed_nanos,id)
                ) SELECT device_id,session_id,observed_ms,latitude,longitude,{TrackGap} OR coalesce(previous_mock,false)
                FROM selected WHERE NOT mock ORDER BY device_id,session_id,elapsed_nanos,id
                """, c);
            cmd.Parameters.AddWithValue("start", start);
            cmd.Parameters.AddWithValue("end", end);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            await using var xml = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            await xml.WriteLineAsync("""<?xml version="1.0" encoding="UTF-8"?><gpx xmlns="http://www.topografix.com/GPX/1/1" version="1.1" creator="Lifeline">""");
            (Guid, Guid)? track = null;
            while (await reader.ReadAsync(ct))
            {
                var next = (reader.GetGuid(0), reader.GetGuid(1));
                if (track != next)
                {
                    if (track != null) await xml.WriteLineAsync("</trkseg></trk>");
                    await xml.WriteLineAsync("<trk><trkseg>");
                    track = next;
                }
                else if (reader.GetBoolean(5)) await xml.WriteLineAsync("</trkseg><trkseg>");
                var time = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)).UtcDateTime;
                var lon = reader.GetDouble(4);
                await xml.WriteLineAsync(FormattableString.Invariant(
                    $"<trkpt lat=\"{reader.GetDouble(3):0.###############}\" lon=\"{(lon == 180 ? -180 : lon):0.###############}\"><time>{time:yyyy-MM-ddTHH:mm:ss.fffZ}</time></trkpt>"));
            }
            if (track != null) await xml.WriteLineAsync("</trkseg></trk>");
            await xml.WriteLineAsync("</gpx>");
        }, "application/gpx+xml", $"lifeline-{from:yyyy-MM-dd}-{to:yyyy-MM-dd}.gpx");
    }
}
