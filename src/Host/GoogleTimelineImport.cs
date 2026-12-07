using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

internal sealed record GoogleTimelineRecord(
    string Id, string Kind, long StartMs, long EndMs, short StartOffsetMinutes, short EndOffsetMinutes,
    double? Latitude, double? Longitude, double? EndLatitude, double? EndLongitude,
    string? PlaceId, string? PlaceName, string? Category, double? Probability, double? DistanceMeters,
    double? AccuracyMeters, double? AltitudeMeters, double? SpeedMetersPerSecond, string? TrackId, bool GapBefore,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TimelineRouteEvidence? RouteEvidence = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] VisitName? VisitName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TripMode? TripMode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReusedName = null)
{
    internal static GoogleTimelineRecord From(string kind, DateTimeOffset start, DateTimeOffset end,
        TimelineCoordinate? position, TimelineCoordinate? destination = null, string? placeId = null,
        string? placeName = null, string? category = null, double? probability = null, double? distance = null,
        TimelineLocation? location = null, string? trackId = null, bool gapBefore = false,
        TimelineRouteEvidence? route = null)
    {
        var row = new GoogleTimelineRecord("", kind, start.ToUnixTimeMilliseconds(), end.ToUnixTimeMilliseconds(),
            (short)start.Offset.TotalMinutes, (short)end.Offset.TotalMinutes, position?.Latitude, position?.Longitude,
            destination?.Latitude, destination?.Longitude, SourceText(placeId), SourceText(placeName),
            SourceText(category), probability, distance, location?.AccuracyMeters, location?.AltitudeMeters,
            location?.SpeedMetersPerSecond, trackId, gapBefore,
            route == null ? null : route with { Source = SourceText(route.Source) });
        return row with { Id = GoogleTimelineImport.Digest(row) };
    }

    static string? SourceText(string? value) => value is { Length: > 0 and <= 1024 } && !value.Contains('\0') ? value : null;
}

internal sealed record GoogleTimelineInventory(string Digest, DateOnly? From, DateOnly? To, long Visits,
    long Trips, long PathPoints, long Positions, long Skipped, long Duplicates, long Excluded, long Conflicts,
    long Importable, string[] Formats, int IgnoredFiles, long RouteGeometries,
    GoogleTimelineCoverage? Coverage = null, DateOnly? FirstImportedDay = null,
    string? Zone = null, IReadOnlyList<GoogleTimelineConflict>? ConflictSamples = null, long SkippedConflicts = 0);

internal sealed record GoogleTimelineDay(DateOnly Day, string Zone, IReadOnlyList<GoogleTimelineRecord> Records, bool Truncated);

internal static class GoogleTimelineImport
{
    const long MaxUpload = 1024L * 1024 * 1024;
    const int BatchSize = 512;
    const int MaxDayRows = 10_000;
    internal const string Table = "google_timeline_records";
    internal const string Columns = "id,kind,start_ms,end_ms,start_offset_minutes,end_offset_minutes,latitude,longitude,end_latitude,end_longitude,place_id,place_name,category,probability,distance_meters,accuracy_meters,altitude_meters,speed_meters_per_second,track_id,gap_before";
    internal const string Range = "int8range(start_ms, greatest(end_ms, start_ms + 1), '[)')";
    internal const string ScopedRecords = $"""
        SELECT * FROM {Table} WHERE {Range} && int8range(@start,@end,'[)')
        UNION ALL
        SELECT g.* FROM {Table} g JOIN (
            SELECT google_id FROM location_visit_names WHERE google_id IS NOT NULL AND arrival_ms IS NOT NULL
                AND {LocationVisitNames.CorrectedRange} && int8range(@start,@end,'[)')
        ) corrected ON g.id=corrected.google_id
        WHERE NOT ({Range} && int8range(@start,@end,'[)'))
        """;
    static readonly JsonSerializerOptions StageJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    static readonly JsonSerializerOptions SummaryJson = new(JsonSerializerDefaults.Web);

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/location-history/google/{operation}", UploadOwner)
            .WithBinaryBody("application/json", "application/octet-stream", "application/zip")
            .WithMatchHeader("Import requires the quoted digest of the previewed file.", required: false)
            .WithMetadata(new RequestSizeLimitAttribute(MaxUpload))
            .Produces<GoogleTimelineInventory>();
        api.MapGet("/location-history/google/day", Day);
    }

    internal static void MapMobile(RouteGroupBuilder mobile)
    {
        mobile.MapGet("/location-history/google/access", CheckMobile).ExcludeFromDescription();
        mobile.MapPost("/location-history/google/{operation}", UploadMobile)
            .WithMetadata(new RequestSizeLimitAttribute(MaxUpload))
            .ExcludeFromDescription();
    }

    static async Task<IResult> CheckMobile(HttpContext phone, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        return await CheckGrant(phone, connection, ct) ?? Results.NoContent();
    }

    static async Task<IResult?> CheckGrant(HttpContext phone, NpgsqlConnection connection, CancellationToken ct)
    {
        await using var tx = await connection.BeginTransactionAsync(ct);
        return await Denied(phone, connection, tx);
    }

    static async Task<IResult?> Denied(HttpContext phone, NpgsqlConnection connection, NpgsqlTransaction tx)
    {
        var grant = await MobileDevices.Access(phone, connection, tx);
        if (grant == null) return Results.Unauthorized();
        return grant.LocationHistoryAccess && grant.GoogleTimelineImport ? null : Results.StatusCode(403);
    }

    static Task<IResult> UploadOwner(string operation, string? conflicts, HttpRequest request, TimeZoneInfo zone,
        NpgsqlDataSource db, CancellationToken ct) => Upload(operation, conflicts, request, false, zone, db, ct);

    static Task<IResult> UploadMobile(string operation, string? conflicts, HttpRequest request, TimeZoneInfo zone,
        NpgsqlDataSource db, CancellationToken ct) => Upload(operation, conflicts, request, true, zone, db, ct);

    internal static string Digest<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    static async Task<IResult> Upload(string operation, string? conflicts, HttpRequest request, bool mobile, TimeZoneInfo zone,
        NpgsqlDataSource db, CancellationToken ct)
    {
        if (operation is not ("preview" or "import")) return Results.NotFound();
        if (conflicts is not (null or "skip" or "keep"))
            return Results.BadRequest(new { error = "Choose whether to keep or skip conflicting records." });
        var apply = operation == "import";
        var skipConflicts = apply && conflicts == "skip";
        var expected = request.Headers.IfMatch.ToString();
        if (apply && (expected.Length != 66 || expected[0] != '"' || expected[^1] != '"'))
            return Results.BadRequest(new { error = "Preview the selected file before importing it." });
        if (request.ContentType is not ("application/json" or "application/octet-stream" or "application/zip"))
            return Results.StatusCode(415);

        await using var connection = await db.OpenConnectionAsync(ct);
        if (mobile && await CheckGrant(request.HttpContext, connection, ct) is { } denied) return denied;
        await using var tx = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition($"""
            CREATE TEMP TABLE google_timeline_stage (
                LIKE {Table} INCLUDING DEFAULTS, route_evidence jsonb, PRIMARY KEY (id)
            ) ON COMMIT DROP;
            CREATE INDEX ON google_timeline_stage(kind,start_ms,end_ms,id) WHERE kind IN ('visit','trip');
            """, transaction: tx, cancellationToken: ct));
        using var sha = SHA256.Create();
        await using var body = new CryptoStream(request.Body, sha, CryptoStreamMode.Read, leaveOpen: true);
        var batch = new List<GoogleTimelineRecord>(BatchSize);
        var collections = new HashSet<GoogleTimelineCollection>();
        long encountered = 0, skipped = 0;
        int ignoredFiles = 0;
        try
        {
            if (request.ContentType == "application/zip")
                ignoredFiles = await GoogleTimelineArchive.Read(body, ReadJson, ct);
            else
                await ReadJson(body, null);
            if (collections.Count == 0) throw new InvalidDataException("No supported Google Timeline collections found.");
            if (batch.Count > 0) await Flush();
        }
        catch (Exception e) when (e is InvalidDataException or JsonException)
        {
            return Results.BadRequest(new { error = "Unsupported or invalid Google Timeline export." });
        }
        var digest = Convert.ToHexString(sha.Hash!);
        if (apply && expected != $"\"{digest}\"")
            return Results.StatusCode(412);
        // Check the grant again after streaming, then hold it until the import commits.
        if (mobile && await Denied(request.HttpContext, connection, tx) is { } revoked) return revoked;
        if (apply) await RouteTracks.Lock(connection, tx);

        // Erasures and live duplicates are checked again at confirmation, under the shared location lock.
        const string classified = $"""
            SELECT records.*, NOT (duplicate OR excluded OR (@skipConflicts AND conflict)) AS eligible
            FROM (
            SELECT s.*,
                EXISTS(SELECT FROM {Table} r WHERE r.id=s.id) AS duplicate,
                (EXISTS(SELECT FROM erased_route_periods e
                    WHERE int8range(s.start_ms, greatest(s.end_ms, s.start_ms + 1), '[)') && int8range(e.start_ms, e.end_ms, '[)'))
                    OR EXISTS(SELECT FROM {GoogleTimelineErasure.Table} e WHERE e.id=s.id)) AS excluded,
                (s.kind IN ('visit','trip') AND (
                    EXISTS(SELECT FROM {Table} r WHERE r.kind=s.kind AND r.start_ms=s.start_ms AND r.end_ms=s.end_ms AND r.id<>s.id)
                    OR EXISTS(SELECT FROM google_timeline_stage r WHERE r.kind IN ('visit','trip') AND r.kind=s.kind
                        AND r.start_ms=s.start_ms AND r.end_ms=s.end_ms AND r.id<>s.id
                        AND NOT EXISTS (SELECT FROM {GoogleTimelineErasure.Table} e WHERE e.id=r.id))
                )) AS conflict
            FROM google_timeline_stage s
            ) records
            """;
        var calendarZone = TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
        var samples = apply ? "NULL::text" : GoogleTimelineConflicts.Projection;
        var totals = await connection.QuerySingleAsync<(long UniqueCount, long Visits, long Trips, long PathPoints, long Positions,
            long Duplicates, long Excluded, long Conflicts, long Importable, long? Start, long? End, long RouteGeometries,
            long? FirstAdded, string? Coverage, string? Samples)>(new CommandDefinition($"""
            WITH classified AS MATERIALIZED ({classified}){GoogleTimelineCoverage.Ctes}
            SELECT count(*), count(*) FILTER(WHERE kind='visit'), count(*) FILTER(WHERE kind='trip'),
                count(*) FILTER(WHERE kind='path'), count(*) FILTER(WHERE kind='position'),
                count(*) FILTER(WHERE duplicate AND NOT excluded), count(*) FILTER(WHERE excluded),
                count(*) FILTER(WHERE conflict AND NOT (duplicate OR excluded)), count(*) FILTER(WHERE eligible),
                min(start_ms),max(greatest(start_ms,end_ms-1)),count(route_evidence),
                min(start_ms) FILTER(WHERE eligible),{GoogleTimelineCoverage.Projection},{samples}
            FROM classified
            """, new { calendarZone, skipConflicts }, tx, cancellationToken: ct));
        var coverage = totals.Coverage == null ? null
            : JsonSerializer.Deserialize<GoogleTimelineCoverage>(totals.Coverage, SummaryJson);
        var conflictSamples = totals.Samples == null ? null
            : JsonSerializer.Deserialize<GoogleTimelineConflict[]>(totals.Samples, SummaryJson);
        if (apply)
        {
            await connection.ExecuteAsync(new CommandDefinition($"""
                INSERT INTO {Table} ({Columns}) SELECT {Columns} FROM ({classified}) incoming
                WHERE eligible ON CONFLICT DO NOTHING;
                INSERT INTO google_timeline_evidence (record_id,route_evidence)
                SELECT s.id,s.route_evidence FROM google_timeline_stage s JOIN {Table} r USING (id)
                WHERE s.route_evidence IS NOT NULL ON CONFLICT DO NOTHING;
                """, new { skipConflicts }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
        }
        var formats = new List<string>(3);
        if (collections.Contains(GoogleTimelineCollection.Segments) || collections.Contains(GoogleTimelineCollection.Signals))
            formats.Add("android");
        if (collections.Contains(GoogleTimelineCollection.Locations)) formats.Add("takeout-records");
        if (collections.Contains(GoogleTimelineCollection.Objects)) formats.Add("takeout-semantic");
        return Results.Ok(new GoogleTimelineInventory(digest, LocalDay(totals.Start, zone), LocalDay(totals.End, zone),
            totals.Visits, totals.Trips, totals.PathPoints, totals.Positions, skipped,
            totals.Duplicates + encountered - totals.UniqueCount, totals.Excluded, totals.Conflicts, totals.Importable,
            formats.ToArray(), ignoredFiles, totals.RouteGeometries, coverage,
            apply ? LocalDay(totals.FirstAdded, zone) : null, calendarZone, conflictSamples, skipConflicts ? totals.Conflicts : 0));

        async Task<bool> ReadJson(Stream source, long? expectedBytes)
        {
            var reader = new GoogleTimelineJson();
            await foreach (var (collection, document) in reader.Read(source, expectedBytes, ct))
            {
                using (document)
                {
                    var root = document.RootElement;
                    switch (collection)
                    {
                        case GoogleTimelineCollection.Segments:
                            await StageSegment(GoogleTimelineDeviceExport.ReadSegment(root));
                            break;
                        case GoogleTimelineCollection.Objects:
                            foreach (var segment in GoogleTimelineTakeout.ReadObject(root)) await StageSegment(segment);
                            break;
                        case GoogleTimelineCollection.Signals:
                            await StageLocation(GoogleTimelineDeviceExport.ReadPosition(root));
                            break;
                        case GoogleTimelineCollection.Locations:
                            await StageLocation(GoogleTimelineTakeout.ReadLocation(root));
                            break;
                    }
                }
            }
            collections.UnionWith(reader.Collections);
            return reader.Collections.Count != 0;
        }

        async Task StageSegment(TimelineSegment segment)
        {
            skipped += segment.Skipped;
            foreach (var row in Flatten(segment)) await Stage(row);
        }

        async Task StageLocation(TimelineLocation? location)
        {
            if (location != null) await Stage(Position("position", location));
            else skipped++;
        }

        async ValueTask Stage(GoogleTimelineRecord row)
        {
            encountered++;
            batch.Add(row);
            if (batch.Count == BatchSize) await Flush();
        }

        async Task Flush()
        {
            await connection.ExecuteAsync(new CommandDefinition($"""
                INSERT INTO google_timeline_stage ({Columns},route_evidence) SELECT {Columns},route_evidence
                FROM jsonb_populate_recordset(NULL::google_timeline_stage, CAST(@data AS jsonb)) ON CONFLICT DO NOTHING
                """, new { data = JsonSerializer.Serialize(batch, StageJson) }, tx, cancellationToken: ct));
            batch.Clear();
        }
    }

    static IEnumerable<GoogleTimelineRecord> Flatten(TimelineSegment segment)
    {
        if (segment.Visit is { } visit)
            yield return GoogleTimelineRecord.From("visit", visit.Start, visit.End, visit.Position,
                placeId: visit.PlaceId, placeName: visit.PlaceName, category: visit.SemanticType, probability: visit.Probability);
        if (segment.Trip is { } trip)
            yield return GoogleTimelineRecord.From("trip", trip.Start, trip.End, trip.Origin, trip.Destination,
                category: trip.Mode, probability: trip.Probability, distance: trip.DistanceMeters, route: trip.RouteEvidence);
        string? trackId = null;
        foreach (var point in segment.Path)
        {
            // Break the track before storing a gap so sorting by time can never bridge a clock reversal.
            var location = point.Location;
            if (trackId == null || point.GapBefore)
                trackId = Digest(new { previous = trackId, anchor = location.At.ToUnixTimeMilliseconds(), location.Position });
            yield return Position("path", location, trackId, point.GapBefore);
        }
    }

    static GoogleTimelineRecord Position(string kind, TimelineLocation location, string? trackId = null, bool gap = false) =>
        GoogleTimelineRecord.From(kind, location.At, location.At, location.Position, category: location.Provider,
            location: location, trackId: trackId, gapBefore: gap);

    static DateOnly? LocalDay(long? ms, TimeZoneInfo zone) => ms is long t
        ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(t), zone).DateTime)
        : null;

    static async Task<GoogleTimelineDay> Day(DateOnly day, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct)
    {
        var (start, end) = RouteTracks.Bounds(day, day, zone);
        await using var connection = await db.OpenConnectionAsync(ct);
        return await ReadDay(day, zone, start, end, connection, null, ct);
    }

    internal static async Task<GoogleTimelineDay> ReadDay(DateOnly day, TimeZoneInfo zone, long start, long end,
        NpgsqlConnection connection, NpgsqlTransaction? tx, CancellationToken ct, string? focus = null, string? kind = null,
        int? newestLimit = null)
    {
        const string sql = $"""
            WITH in_scope AS ({ScopedRecords}), within_day AS MATERIALIZED (
                SELECT *,lag(start_ms) OVER (PARTITION BY track_id ORDER BY start_ms,id) AS previous
                FROM in_scope WHERE CAST(@kind AS text) IS NULL OR kind=@kind
            ) SELECT row_to_json(day_record)::text FROM (
                SELECT v.id,kind,v.start_ms AS "startMs",v.end_ms AS "endMs",
                    start_offset_minutes AS "startOffsetMinutes",end_offset_minutes AS "endOffsetMinutes",
                    latitude,longitude,end_latitude AS "endLatitude",end_longitude AS "endLongitude",
                    place_id AS "placeId",coalesce(n.name,place_name) AS "placeName",category,probability,distance_meters AS "distanceMeters",
                    accuracy_meters AS "accuracyMeters",altitude_meters AS "altitudeMeters",speed_meters_per_second AS "speedMetersPerSecond",
                    track_id AS "trackId",(gap_before OR (kind='path' AND EXISTS(
                        SELECT FROM erased_route_periods e WHERE previous IS NOT NULL
                            AND e.start_ms<v.start_ms AND e.end_ms>previous))) AS "gapBefore",
                    CASE WHEN CAST(@kind AS text) IS NULL THEN route_evidence END AS "routeEvidence",
                    CASE WHEN n.id IS NOT NULL THEN jsonb_build_object(
                        'id','named-'||replace(n.id::text,'-',''),'name',n.name,'revision',n.revision,
                        'arrivalMs',n.arrival_ms,'departureMs',n.departure_ms,'reuseName',n.reuse_name,
                        'radiusMeters',CASE WHEN n.reuse_name THEN n.reuse_radius_meters END,
                        'position',CASE WHEN n.corrected_latitude IS NOT NULL THEN
                            jsonb_build_object('latitude',n.corrected_latitude,'longitude',n.corrected_longitude) END) END AS "visitName",
                    CASE WHEN m.id IS NOT NULL THEN jsonb_build_object(
                        'id','mode-'||replace(m.id::text,'-',''),'mode',m.mode,'revision',m.revision) END AS "tripMode"
                FROM within_day v LEFT JOIN google_timeline_evidence ON v.id=record_id
                LEFT JOIN location_visit_names n ON n.google_id=v.id
                LEFT JOIN location_trip_modes m ON m.google_id=v.id
                WHERE n.arrival_ms IS NULL OR {LocationVisitNames.CorrectedRange} && int8range(@start,@end,'[)')
                ORDER BY coalesce(kind IN ('visit','trip') AND v.id=CAST(@focus AS text),false) DESC,
                    (kind IN ('visit','trip')) DESC,
                    CASE WHEN @newest THEN coalesce(n.arrival_ms,v.start_ms) END DESC NULLS LAST,
                    coalesce(n.arrival_ms,v.start_ms),v.id LIMIT @limit
            ) day_record
            """;
        var size = newestLimit ?? MaxDayRows;
        var rows = (await connection.QueryAsync<string>(new CommandDefinition(sql,
            new { start, end, focus, kind, newest = newestLimit.HasValue, limit = size + 1 }, tx, cancellationToken: ct))).AsList();
        return new(day, zone.Id, rows.Take(size)
            .Select(row => JsonSerializer.Deserialize<GoogleTimelineRecord>(row, Database.Json)!).ToArray(), rows.Count > size);
    }
}
