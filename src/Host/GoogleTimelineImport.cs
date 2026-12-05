using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

internal sealed record GoogleTimelineRecord(
    string Id, string Kind, long StartMs, long EndMs, short StartOffsetMinutes, short EndOffsetMinutes,
    double? Latitude, double? Longitude, double? EndLatitude, double? EndLongitude,
    string? PlaceId, string? PlaceName, string? Category, double? Probability, double? DistanceMeters,
    double? AccuracyMeters, double? AltitudeMeters, double? SpeedMetersPerSecond, string? TrackId, bool GapBefore)
{
    internal static GoogleTimelineRecord From(string kind, DateTimeOffset start, DateTimeOffset end,
        TimelineCoordinate? position, TimelineCoordinate? destination = null, string? placeId = null,
        string? placeName = null, string? category = null, double? probability = null, double? distance = null,
        TimelineLocation? location = null, string? trackId = null, bool gapBefore = false)
    {
        var row = new GoogleTimelineRecord("", kind, start.ToUnixTimeMilliseconds(), end.ToUnixTimeMilliseconds(),
            (short)start.Offset.TotalMinutes, (short)end.Offset.TotalMinutes, position?.Latitude, position?.Longitude,
            destination?.Latitude, destination?.Longitude, SourceText(placeId), SourceText(placeName),
            SourceText(category), probability, distance, location?.AccuracyMeters, location?.AltitudeMeters,
            location?.SpeedMetersPerSecond, trackId, gapBefore);
        return row with { Id = GoogleTimelineImport.Digest(row) };
    }

    static string? SourceText(string? value) => value is { Length: > 0 and <= 1024 } && !value.Contains('\0') ? value : null;
}

internal sealed record GoogleTimelineInventory(string Digest, DateOnly? From, DateOnly? To, long Visits,
    long Trips, long PathPoints, long Positions, long Skipped, long Duplicates, long Excluded, long Conflicts, long Importable);

internal sealed record GoogleTimelineDay(DateOnly Day, string Zone, IReadOnlyList<GoogleTimelineRecord> Records, bool Truncated);

internal static class GoogleTimelineImport
{
    const long MaxUpload = 1024L * 1024 * 1024;
    const int BatchSize = 512;
    const int MaxDayRows = 10_000;
    const string Table = "google_timeline_records";
    internal const string Columns = "id,kind,start_ms,end_ms,start_offset_minutes,end_offset_minutes,latitude,longitude,end_latitude,end_longitude,place_id,place_name,category,probability,distance_meters,accuracy_meters,altitude_meters,speed_meters_per_second,track_id,gap_before";
    internal const string Range = "int8range(start_ms, greatest(end_ms, start_ms + 1), '[)')";
    static readonly JsonSerializerOptions StageJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/location-history/google/{operation}", Upload)
            .WithBinaryBody("application/json", "application/octet-stream")
            .WithMatchHeader("Import requires the quoted digest of the previewed file.", required: false)
            .WithMetadata(new RequestSizeLimitAttribute(MaxUpload))
            .Produces<GoogleTimelineInventory>();
        api.MapGet("/location-history/google/day", Day);
    }

    internal static string Digest<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    static async Task<IResult> Upload(string operation, HttpRequest request, TimeZoneInfo zone,
        NpgsqlDataSource db, CancellationToken ct)
    {
        if (operation is not ("preview" or "import")) return Results.NotFound();
        var apply = operation == "import";
        var expected = request.Headers.IfMatch.ToString();
        if (apply && (expected.Length != 66 || expected[0] != '"' || expected[^1] != '"'))
            return Results.BadRequest(new { error = "Preview the selected file before importing it." });
        if (request.ContentType is not ("application/json" or "application/octet-stream"))
            return Results.StatusCode(415);

        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition($"""
            CREATE TEMP TABLE google_timeline_stage (LIKE {Table} INCLUDING DEFAULTS, PRIMARY KEY (id)) ON COMMIT DROP
            """, transaction: tx, cancellationToken: ct));
        using var sha = SHA256.Create();
        await using var body = new CryptoStream(request.Body, sha, CryptoStreamMode.Read, leaveOpen: true);
        var batch = new List<GoogleTimelineRecord>(BatchSize);
        long encountered = 0, skipped = 0;
        try
        {
            await foreach (var (collection, document) in new GoogleTimelineJson().Read(body, ct))
            {
                using (document)
                {
                    if (collection == GoogleTimelineCollection.Segments)
                    {
                        var segment = GoogleTimelineDeviceExport.ReadSegment(document.RootElement);
                        skipped += segment.Skipped;
                        foreach (var row in Flatten(segment)) await Stage(row);
                    }
                    else if (GoogleTimelineDeviceExport.ReadPosition(document.RootElement) is { } location)
                        await Stage(Position("position", location));
                    else skipped++;
                }
            }
            if (batch.Count > 0) await Flush();
        }
        catch (Exception e) when (e is InvalidDataException or JsonException)
        {
            return Results.BadRequest(new { error = "Unsupported or invalid Google Timeline JSON." });
        }
        var digest = Convert.ToHexString(sha.Hash!);
        if (apply && expected != $"\"{digest}\"")
            return Results.StatusCode(412);
        if (apply) await RouteTracks.Lock(connection, tx);

        // Erasures and live duplicates are checked again at confirmation, under the shared location lock.
        const string classified = $"""
            SELECT s.*,
                EXISTS(SELECT FROM {Table} r WHERE r.id=s.id) AS duplicate,
                EXISTS(SELECT FROM erased_route_periods e
                    WHERE int8range(s.start_ms, greatest(s.end_ms, s.start_ms + 1), '[)') && int8range(e.start_ms, e.end_ms, '[)')) AS excluded,
                EXISTS(SELECT FROM {Table} r WHERE s.kind IN ('visit','trip') AND r.kind=s.kind
                    AND r.start_ms=s.start_ms AND r.end_ms=s.end_ms AND r.id<>s.id) AS conflict
            FROM google_timeline_stage s
            """;
        var totals = await connection.QuerySingleAsync<(long UniqueCount, long Visits, long Trips, long PathPoints, long Positions,
            long Duplicates, long Excluded, long Conflicts, long Importable, long? Start, long? End)>(new CommandDefinition($"""
            WITH classified AS MATERIALIZED ({classified})
            SELECT count(*), count(*) FILTER(WHERE kind='visit'), count(*) FILTER(WHERE kind='trip'),
                count(*) FILTER(WHERE kind='path'), count(*) FILTER(WHERE kind='position'),
                count(*) FILTER(WHERE duplicate AND NOT excluded), count(*) FILTER(WHERE excluded),
                count(*) FILTER(WHERE conflict AND NOT (duplicate OR excluded)), count(*) FILTER(WHERE NOT (duplicate OR excluded)),
                min(start_ms),max(greatest(start_ms,end_ms-1))
            FROM classified
            """, transaction: tx, cancellationToken: ct));
        if (apply)
        {
            await connection.ExecuteAsync(new CommandDefinition($"""
                INSERT INTO {Table} ({Columns}) SELECT {Columns} FROM ({classified}) eligible
                WHERE NOT (duplicate OR excluded) ON CONFLICT DO NOTHING
                """, transaction: tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
        }
        return Results.Ok(new GoogleTimelineInventory(digest, LocalDay(totals.Start, zone), LocalDay(totals.End, zone),
            totals.Visits, totals.Trips, totals.PathPoints, totals.Positions, skipped,
            totals.Duplicates + encountered - totals.UniqueCount, totals.Excluded, totals.Conflicts, totals.Importable));

        async ValueTask Stage(GoogleTimelineRecord row)
        {
            encountered++;
            batch.Add(row);
            if (batch.Count == BatchSize) await Flush();
        }

        async Task Flush()
        {
            await connection.ExecuteAsync(new CommandDefinition($"""
                INSERT INTO google_timeline_stage ({Columns}) SELECT {Columns}
                FROM jsonb_populate_recordset(NULL::{Table}, CAST(@data AS jsonb)) ON CONFLICT DO NOTHING
                """, new { data = JsonSerializer.Serialize(batch, StageJson) }, tx, cancellationToken: ct));
            batch.Clear();
        }
    }

    static IEnumerable<GoogleTimelineRecord> Flatten(TimelineDeviceSegment segment)
    {
        if (segment.Visit is { } visit)
            yield return GoogleTimelineRecord.From("visit", visit.Start, visit.End, visit.Position,
                placeId: visit.PlaceId, placeName: visit.PlaceName, category: visit.SemanticType, probability: visit.Probability);
        if (segment.Trip is { } trip)
            yield return GoogleTimelineRecord.From("trip", trip.Start, trip.End, trip.Origin, trip.Destination,
                category: trip.Mode, probability: trip.Probability, distance: trip.DistanceMeters);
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
        const string sql = $"""
            SELECT id,kind,start_ms AS StartMs,end_ms AS EndMs,
                start_offset_minutes AS StartOffsetMinutes,end_offset_minutes AS EndOffsetMinutes,
                latitude,longitude,end_latitude AS EndLatitude,end_longitude AS EndLongitude,
                place_id AS PlaceId,place_name AS PlaceName,category,probability,distance_meters AS DistanceMeters,
                accuracy_meters AS AccuracyMeters,altitude_meters AS AltitudeMeters,speed_meters_per_second AS SpeedMetersPerSecond,
                track_id AS TrackId,gap_before AS GapBefore
            FROM {Table} WHERE {Range} && int8range(@start,@end,'[)')
            ORDER BY (kind IN ('visit','trip')) DESC,start_ms,id LIMIT @limit
            """;
        await using var connection = await db.OpenConnectionAsync(ct);
        var rows = (await connection.QueryAsync<GoogleTimelineRecord>(new CommandDefinition(sql,
            new { start, end, limit = MaxDayRows + 1 }, cancellationToken: ct))).AsList();
        var truncated = rows.Count > MaxDayRows;
        if (truncated) rows.RemoveAt(MaxDayRows);
        return new(day, zone.Id, rows, truncated);
    }
}
