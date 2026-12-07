using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

sealed record GpxRouteInventory(string Digest, DateOnly? From, DateOnly? To, long Tracks, long Points,
    long Skipped, long Duplicates, long Excluded, long Importable, long Imported, DateOnly? FirstImportedDay, string Zone);

static partial class GpxRouteImport
{
    const long MaxUpload = 64L * 1024 * 1024;
    const int MaxPoints = 500_000;
    const string Namespace11 = "http://www.topografix.com/GPX/1/1";
    const string Namespace10 = "http://www.topografix.com/GPX/1/0";
    const string Marker = "gpx-import";
    static readonly Guid ImportDevice = new("c4f15db4-3c76-4972-af23-62c3880d3a6e");
    // Mobile uploads record a nonempty paired device ID in accepted_by. The marker is retained in portable archives.
    internal const string Imported = $"(provider='{Marker}' AND accepted_by='00000000-0000-0000-0000-000000000000')";

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]+)?(?:Z|[+-][0-9]{2}:[0-9]{2})\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex ZonedTimestamp();

    sealed record Inventory(long? FirstMs, long? LastMs, long Tracks, long Points, long Duplicates,
        long Excluded, long Importable, long Imported, long? FirstImportedMs);

    internal static void Map(RouteGroupBuilder api) => api.MapPost("/routes/gpx/{operation}", Upload)
        .WithBinaryBody("application/gpx+xml", "application/octet-stream", "application/xml", "text/xml")
        .WithMatchHeader("Import requires the quoted digest of the previewed GPX file.", required: false)
        .WithMetadata(new RequestSizeLimitAttribute(MaxUpload))
        .Produces<GpxRouteInventory>().Produces(400).Produces(404).Produces(412).Produces(413).Produces(415);

    static async Task<IResult> Upload(string operation, HttpRequest request, NpgsqlDataSource db, TimeZoneInfo zone,
        CancellationToken ct)
    {
        if (operation is not ("preview" or "import")) return Results.NotFound();
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || type.MediaType?.ToLowerInvariant() is not ("application/gpx+xml" or "application/octet-stream" or "application/xml" or "text/xml"))
            return Results.StatusCode(415);
        if (request.ContentLength > MaxUpload) return Results.StatusCode(413);
        bool apply = operation == "import";
        var expected = request.Headers.IfMatch.ToString();
        if (apply && (expected.Length != 66 || expected[0] != '"' || expected[^1] != '"'))
            return Results.BadRequest(new { error = "Preview the GPX file before importing it." });

        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("""
            CREATE TEMP TABLE gpx_stage(ordinal integer NOT NULL, track uuid NOT NULL, observed_ms bigint NOT NULL,
                latitude double precision NOT NULL, longitude double precision NOT NULL, gap_before boolean NOT NULL) ON COMMIT DROP
            """, transaction: tx, cancellationToken: ct));

        using var sha = SHA256.Create();
        await using var body = new CryptoStream(request.Body, sha, CryptoStreamMode.Read, leaveOpen: true);
        var (min, max) = RouteTracks.Bounds(new(1970, 1, 1), new(9998, 12, 31), zone);
        int skipped;
        try
        {
            await using var stage = await connection.BeginBinaryImportAsync("""
                COPY gpx_stage(ordinal,track,observed_ms,latitude,longitude,gap_before) FROM STDIN (FORMAT BINARY)
                """, ct);
            skipped = await Read(body, stage, min, max, ct);
            await stage.CompleteAsync(ct);
        }
        catch (Exception e) when (e is XmlException or InvalidDataException)
        {
            return Results.BadRequest(new { error = "Invalid GPX 1.0 or 1.1 track file, or more than 500,000 track points." });
        }

        var digest = Convert.ToHexString(sha.Hash!);
        if (apply && expected != $"\"{digest}\"") return Results.StatusCode(412);
        if (apply) await RouteTracks.Lock(connection, tx);
        var now = DateTimeOffset.UtcNow;
        var counts = await connection.QuerySingleAsync<Inventory>(new CommandDefinition("""
            WITH ranked AS (
                SELECT s.*,row_number() OVER (PARTITION BY observed_ms,round(latitude::numeric,9),round(longitude::numeric,9)
                    ORDER BY ordinal) AS occurrence FROM gpx_stage s
            ), classified AS MATERIALIZED (
                SELECT s.*,CASE
                    WHEN EXISTS(SELECT FROM erased_route_periods e WHERE s.observed_ms>=e.start_ms AND s.observed_ms<e.end_ms) THEN 'excluded'
                    WHEN s.occurrence>1 OR EXISTS(
                        SELECT FROM route_points p WHERE p.observed_ms=s.observed_ms AND NOT p.mock
                            AND abs(p.latitude-s.latitude)<1e-9
                            AND (abs(p.longitude-s.longitude)<1e-9 OR abs(p.longitude-s.longitude)>359.999999999)
                    ) THEN 'duplicate' ELSE 'new' END AS state FROM ranked s
            ), ordered AS (
                SELECT *,lag(state) OVER (PARTITION BY track ORDER BY ordinal) AS previous_state FROM classified
            ), saved AS (
                -- GPX has no monotonic device clock. The order slot represents file order for imported rows.
                INSERT INTO route_points(device_id,id,session_id,observed_ms,received_ms,elapsed_nanos,latitude,longitude,
                    accuracy_meters,provider,precise_permission,profile,interval_seconds,gap_before,zone,mock,accepted_by,ingested_at)
                SELECT @device,gen_random_uuid(),track,observed_ms,@received,ordinal,latitude,longitude,
                    NULL,@marker,false,'imported',1,gap_before OR previous_state IS DISTINCT FROM 'new',
                    'UTC',false,'00000000-0000-0000-0000-000000000000',@now
                FROM ordered WHERE @apply AND state='new' RETURNING observed_ms
            ) SELECT min(observed_ms) AS FirstMs,max(observed_ms) AS LastMs,count(DISTINCT track) AS Tracks,
                count(*) AS Points,count(*) FILTER(WHERE state='duplicate') AS Duplicates,
                count(*) FILTER(WHERE state='excluded') AS Excluded,count(*) FILTER(WHERE state='new') AS Importable,
                (SELECT count(*) FROM saved) AS Imported,(SELECT min(observed_ms) FROM saved) AS FirstImportedMs
            FROM classified
            """, new { device = ImportDevice, received = now.ToUnixTimeMilliseconds(), now = now.UtcDateTime, marker = Marker, apply },
            tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        DateOnly? Day(long? milliseconds) => milliseconds is long ms
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone).DateTime) : null;
        return Results.Ok(new GpxRouteInventory(digest, Day(counts.FirstMs), Day(counts.LastMs), counts.Tracks,
            counts.Points, skipped, counts.Duplicates, counts.Excluded, counts.Importable, counts.Imported, Day(counts.FirstImportedMs), zone.Id));
    }

    static async Task<int> Read(Stream body, NpgsqlBinaryImporter stage, long min, long max, CancellationToken ct)
    {
        using var reader = XmlReader.Create(body, new XmlReaderSettings
        {
            Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxUpload,
        });
        if (await reader.MoveToContentAsync() != XmlNodeType.Element || reader.LocalName != "gpx"
            || (reader.NamespaceURI, reader.GetAttribute("version")) is not ((Namespace10, "1.0") or (Namespace11, "1.1")))
            throw new InvalidDataException("Expected a GPX document.");
        var ns = reader.NamespaceURI;
        var track = Guid.Empty;
        bool segment = false, first = true;
        long? previous = null;
        int ordinal = 0, skipped = 0;
        while (await reader.ReadAsync())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.Depth == 1) track = Element(reader, ns, "trk") && !reader.IsEmptyElement ? Guid.NewGuid() : Guid.Empty;
            if (reader.Depth == 2)
            {
                segment = track != Guid.Empty && Element(reader, ns, "trkseg") && !reader.IsEmptyElement;
                first = true;
                previous = null;
            }
            if (!segment || reader.Depth != 3 || !Element(reader, ns, "trkpt")) continue;
            if (++ordinal > MaxPoints) throw new InvalidDataException("Too many GPX track points.");
            var latitude = Coordinate(reader.GetAttribute("lat"), 90);
            var longitude = Coordinate(reader.GetAttribute("lon"), 180);
            var observed = await ReadTimestamp(reader, ns, min, max, ct);
            if (latitude == null || longitude == null || observed == null)
            {
                skipped++;
                first = true;
                continue;
            }
            await stage.StartRowAsync(ct);
            await stage.WriteAsync(ordinal, ct);
            await stage.WriteAsync(track, ct);
            await stage.WriteAsync(observed.Value, ct);
            await stage.WriteAsync(latitude.Value, ct);
            await stage.WriteAsync(longitude == 180 ? -180d : longitude.Value, ct);
            await stage.WriteAsync(first || observed <= previous, ct);
            first = false;
            previous = observed;
        }
        return skipped;
    }

    static bool Element(XmlReader reader, string ns, string name) =>
        reader.NodeType == XmlNodeType.Element && reader.NamespaceURI == ns && reader.LocalName == name;

    static double? Coordinate(string? raw, double limit) =>
        double.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite |
            NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var value) && value >= -limit && value <= limit
            ? value : null;

    static async Task<long?> ReadTimestamp(XmlReader reader, string ns, long min, long max, CancellationToken ct)
    {
        if (reader.IsEmptyElement) return null;
        var depth = reader.Depth;
        bool found = false;
        long? time = null;
        while (await reader.ReadAsync() && reader.Depth > depth)
        {
            ct.ThrowIfCancellationRequested();
            if (reader.Depth != depth + 1 || !Element(reader, ns, "time")) continue;
            using var field = reader.ReadSubtree();
            await field.ReadAsync();
            var stamp = (await field.ReadElementContentAsStringAsync()).Trim();
            if (!found && stamp.Length <= 50 && ZonedTimestamp().IsMatch(stamp)
                && DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            {
                var milliseconds = value.ToUnixTimeMilliseconds();
                if (milliseconds >= min && milliseconds < max) time = milliseconds;
            }
            else time = null;
            found = true;
        }
        return time;
    }
}
