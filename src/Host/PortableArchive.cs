using System.Data;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace Life;

static class PortableArchive
{
    // Fixed table and column lists form the versioned exchange format. No archive-supplied SQL.
    static readonly (string Name, string Columns)[] LegacyTables =
    [
        ("entry_types", "key,version,label,fields"),
        ("sources", "id,kind,label,entity,interval_minutes,start_day,backfill_day"),
        (
            "entries",
            "id,type,type_version,observed_at,recorded_at,ingested_at,zone,values_json,version,original_hash,deleted,input_method"
        ),
        ("entry_revisions", "entry_id,version,observed_at,values_json,replaced_at"),
        ("raw_records", "source_id,dataset,day,hash,received_at,payload"),
        ("points", "source_id,dataset,day,metric,observed_at,value,state,unit"),
        ("nights", "source_id,day,start_at,end_at,seconds,score"),
        ("source_windows", "source_id,dataset,day,received_at,record_count"),
        ("analysis_experiments", "id,name,baseline_start,change_start,end_day"),
        ("erased_entries", "id"),
        ("excluded_days", "source_id,day"),
    ];
    static readonly (string Name, string Columns)[] VersionTwo =
    [
        .. LegacyTables,
        ("experiment_protocols", "experiment_id,version,created_at,definition,phases"),
        ("experiment_days", "experiment_id,version,day,adherence,illness,travel,note,revision"),
        ("erased_experiments", "id"),
    ];
    static readonly (string Name, string Columns)[] VersionThree =
    [
        .. VersionTwo,
        ("erased_photos", "id"),
    ];
    static readonly (string Name, string Columns)[] VersionFour =
    [
        .. VersionThree,
        ("erased_route_periods", "id,start_ms,end_ms"),
        ("route_points", "device_id,id,session_id,observed_ms,received_ms,elapsed_nanos,latitude,longitude,accuracy_meters,provider,precise_permission,profile,interval_seconds,gap_before,zone,mock,accepted_by,ingested_at"),
    ];
    static readonly (string Name, string Columns)[] VersionFive =
    [
        .. VersionFour,
        ("erased_screen_periods", "id,start_ms,end_ms"),
        ("screen_intervals", "device_id,id,start_ms,end_ms,interactive,accepted_by,ingested_at"),
    ];
    static readonly (string Name, string Columns)[] VersionSix =
    [
        .. VersionFive,
        ("home_attributes", "source_id,attribute_name,unit_attribute,fixed_unit"),
    ];
    static readonly (string Name, string Columns)[] VersionSeven =
    [
        .. VersionSix,
        ("home_entity_periods", "source_id,until_at,entity"),
    ];
    static readonly (string Name, string Columns)[] VersionEight =
    [
        .. VersionSeven,
        ("night_corrections", "source_id,day,revision,recorded_at,original_seconds,original_score,seconds,score"),
    ];
    static readonly (string Name, string Columns)[] VersionNine =
    [
        .. VersionEight,
        ("google_timeline_records", GoogleTimelineImport.Columns + ",ingested_at"),
    ];
    static readonly (string Name, string Columns)[] VersionTen =
    [
        .. VersionNine,
        ("google_timeline_evidence", "record_id,route_evidence"),
    ];
    static readonly (string Name, string Columns)[] VersionEleven =
    [
        .. VersionTen,
        (LocationVisitNames.Table, LocationVisitNames.Columns),
    ];
    static readonly (string Name, string Columns)[] VersionTwelve =
    [
        .. VersionTen,
        (LocationVisitNames.Table, LocationVisitNames.Columns + ",arrival_ms,departure_ms"),
        (LocationTripModes.Table, LocationTripModes.Columns),
    ];
    static readonly (string Name, string Columns)[] VersionThirteen =
    [
        .. VersionTen,
        (LocationVisitNames.Table, LocationVisitNames.PositionColumns),
        (LocationTripModes.Table, LocationTripModes.Columns),
    ];
    static readonly (string Name, string Columns)[] VersionFourteen =
    [
        .. VersionTen,
        (LocationVisitNames.Table, LocationVisitNames.PositionColumns + ",reuse_name"),
        (LocationTripModes.Table, LocationTripModes.Columns),
    ];
    static readonly (string Name, string Columns)[] VersionFifteen =
    [
        .. VersionFourteen,
        (ManualLocationVisits.Table, ManualLocationVisits.Columns),
        ("erased_manual_visits", "id"),
    ];
    static readonly (string Name, string Columns)[] VersionSixteen =
    [
        .. VersionFifteen,
        (GoogleTimelineErasure.Table, "id"),
    ];
    static readonly (string Name, string Columns)[] VersionSeventeen =
    [
        .. VersionSixteen,
        (ManualLocationTrips.Table, ManualLocationTrips.Columns),
        (ManualLocationTrips.ErasedTable, "id"),
    ];
    static readonly (string Name, string Columns)[] Tables = VersionSeventeen
        .Select(table => table.Name == LocationVisitNames.Table
            ? (table.Name, LocationVisitNames.ReuseColumns) : table).ToArray();
    const string ArchiveFormat = "lifeline-csv-19";
    const long ArchiveLimit = 32L * 1024 * 1024 * 1024;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/archive", Export).WithBinaryDownload("application/zip");
        api.MapPost("/archive/import", Import)
            .WithBinaryBody("application/zip")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(ArchiveLimit));
    }

    static async Task<IResult> Export(NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        var file = new FileStream(
            Path.GetTempFileName(),
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None,
            65536,
            FileOptions.DeleteOnClose
        );
        try
        {
            await using var c = await db.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
            {
                var photos = (
                    await c.QueryAsync<MealPhotos.Attachment>(
                        "SELECT id,entry_id AS EntryId,checksum FROM meal_photos ORDER BY id",
                        transaction: tx
                    )
                ).ToArray();
                await using (var stream = zip.CreateEntry("manifest.json").Open())
                    await JsonSerializer.SerializeAsync(
                        stream,
                        new
                        {
                            format = ArchiveFormat,
                            photos,
                            zone = zone.Id,
                            createdAt = DateTime.UtcNow,
                            encoding = "UTF-8",
                            origin = "Garmin, Home Assistant and journal entries",
                            liveSources = (
                                await c.QueryAsync<Guid>(
                                    "SELECT id FROM sources WHERE live_enabled",
                                    transaction: tx
                                )
                            ).ToArray(),
                            definitions = "entry_types.csv",
                            journal = JournalExport.ArchiveEntry,
                            units = "points.unit",
                        },
                        Database.Json,
                        cancellationToken: ct
                    );
                foreach (var (table, columns) in Tables)
                {
                    using var writer = new StreamWriter(
                        zip.CreateEntry(table + ".csv").Open(),
                        new UTF8Encoding(false)
                    );
                    using var source = await c.BeginTextExportAsync(
                        $"COPY (SELECT {columns} FROM {table}) TO STDOUT WITH (FORMAT CSV,HEADER true)",
                        ct
                    );
                    await CopyText(source, writer, ct);
                }
                await using (var stream = zip.CreateEntry(JournalExport.ArchiveEntry).Open())
                    await JournalExport.Write(stream, c, tx, zone, null, null, ct);
                foreach (var photo in photos)
                {
                    var image = await c.QuerySingleAsync<byte[]>(
                        "SELECT image FROM meal_photos WHERE id=@Id",
                        photo,
                        tx
                    );
                    await using var target = zip.CreateEntry(
                            MealPhotos.PathFor(photo.Id),
                            CompressionLevel.Fastest
                        )
                        .Open();
                    await target.WriteAsync(image, ct);
                }
            }
            await tx.CommitAsync(ct);
            file.Position = 0;
            return Results.File(
                file,
                "application/zip",
                "daglicht-" + DateTime.UtcNow.ToString("yyyy-MM-dd") + ".zip"
            );
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    static async Task CopyText(TextReader source, TextWriter target, CancellationToken ct)
    {
        var buffer = new char[32768];
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(), ct)) > 0)
            await target.WriteAsync(buffer.AsMemory(0, count), ct);
    }

    static async Task<IResult> Import(
        HttpRequest request,
        NpgsqlDataSource db,
        IConfiguration cfg,
        Privacy privacy,
        CancellationToken ct
    )
    {
        if (request.ContentType != "application/zip")
            return Results.StatusCode(415);
        await using var file = new FileStream(
            Path.GetTempFileName(),
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None,
            65536,
            FileOptions.DeleteOnClose
        );
        await request.Body.CopyToAsync(file, ct);
        file.Position = 0;
        try
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, true);
            if (
                zip.Entries.Sum(e => e.Length) > ArchiveLimit
                || zip.Entries.Select(e => e.FullName).Distinct(StringComparer.Ordinal).Count()
                    != zip.Entries.Count
            )
                return Results.BadRequest(new { error = "Invalid archive size." });
            var manifest = zip.GetEntry("manifest.json");
            if (manifest == null || manifest.Length > 16 * 1024 * 1024)
                return Results.BadRequest(new { error = "Missing manifest." });
            Guid[] liveSources = [];
            MealPhotos.Attachment[] photos = [];
            var tables = Tables;
            using (var stream = manifest.Open())
            {
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                var format = doc.RootElement.String("format");
                if (format == "daglicht-csv-1")
                    tables = LegacyTables;
                else if (format == "lifeline-csv-2")
                    tables = VersionTwo;
                else if (
                    format is "lifeline-csv-3" or "lifeline-csv-4" or "lifeline-csv-5" or "lifeline-csv-6" or "lifeline-csv-7" or "lifeline-csv-8" or "lifeline-csv-9" or "lifeline-csv-10" or "lifeline-csv-11" or "lifeline-csv-12" or "lifeline-csv-13" or "lifeline-csv-14" or "lifeline-csv-15" or "lifeline-csv-16" or "lifeline-csv-17" or "lifeline-csv-18" or ArchiveFormat
                    && doc.RootElement.TryGetProperty("photos", out var list)
                )
                {
                    if (format == "lifeline-csv-3") tables = VersionThree;
                    if (format == "lifeline-csv-4") tables = VersionFour;
                    if (format == "lifeline-csv-5") tables = VersionFive;
                    if (format == "lifeline-csv-6") tables = VersionSix;
                    if (format == "lifeline-csv-7") tables = VersionSeven;
                    if (format == "lifeline-csv-8") tables = VersionEight;
                    if (format == "lifeline-csv-9") tables = VersionNine;
                    if (format == "lifeline-csv-10") tables = VersionTen;
                    if (format == "lifeline-csv-11") tables = VersionEleven;
                    if (format == "lifeline-csv-12") tables = VersionTwelve;
                    if (format == "lifeline-csv-13") tables = VersionThirteen;
                    if (format == "lifeline-csv-14") tables = VersionFourteen;
                    if (format == "lifeline-csv-15") tables = VersionFifteen;
                    if (format == "lifeline-csv-16") tables = VersionSixteen;
                    if (format == "lifeline-csv-17") tables = VersionSeventeen;
                    photos = list.Deserialize<MealPhotos.Attachment[]>(Database.Json)
                        ?? throw new InvalidDataException("Missing photo manifest.");
                }
                else
                    return Results.BadRequest(new { error = "Unknown archive format." });
                var journalFiles = format == ArchiveFormat ? 1 : 0;
                if (journalFiles == 1 && (doc.RootElement.String("journal") != JournalExport.ArchiveEntry
                    || zip.GetEntry(JournalExport.ArchiveEntry) == null))
                    return Results.BadRequest(new { error = "Missing journal export." });
                if (
                    zip.Entries.Count != tables.Length + photos.Length + 1 + journalFiles
                    || photos.Any(p => p == null || p.Id == Guid.Empty || p.EntryId == Guid.Empty)
                    || photos.Select(p => p.Id).Distinct().Count() != photos.Length
                    || photos.Select(p => p.EntryId).Distinct().Count() != photos.Length
                )
                    return Results.BadRequest(new { error = "Archive file count mismatch." });
                if (doc.RootElement.TryGetProperty("liveSources", out var live))
                    liveSources = live.Deserialize<Guid[]>() ?? [];
            }
            await using var c = await db.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(ct);
            await RouteTracks.Lock(c, tx);
            await c.ExecuteAsync(
                "LOCK TABLE garmin_account,sources,home_account,entry_types,entries,analysis_experiments IN ACCESS EXCLUSIVE MODE",
                transaction: tx
            );
            if (
                await c.ExecuteScalarAsync<bool>(
                    $"SELECT EXISTS(SELECT FROM screen_intervals) OR EXISTS(SELECT FROM route_points) OR EXISTS(SELECT FROM google_timeline_records) OR EXISTS(SELECT FROM {ManualLocationVisits.Table}) OR EXISTS(SELECT FROM {ManualLocationTrips.Table}) OR EXISTS(SELECT FROM entries) OR EXISTS(SELECT FROM sources) OR EXISTS(SELECT FROM garmin_account) OR EXISTS(SELECT FROM home_account) OR EXISTS(SELECT FROM analysis_experiments) OR EXISTS(SELECT FROM entry_types WHERE NOT (key=ANY(@keys)))",
                    new { keys = Catalog.Builtins.Select(t => t.Key).ToArray() },
                    tx
                )
            )
                return Results.Conflict(new { error = "Import requires an empty installation." });
            foreach (var (table, columns) in tables)
            {
                var entry = zip.GetEntry(table + ".csv");
                if (entry == null)
                    return Results.BadRequest(new { error = "Missing file: " + table });
                await c.ExecuteAsync(
                    $"CREATE TEMP TABLE stage ON COMMIT DROP AS SELECT {columns} FROM {table} WITH NO DATA",
                    transaction: tx
                );
                using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                {
                    await using var target = await c.BeginTextImportAsync(
                        $"COPY stage({columns}) FROM STDIN WITH (FORMAT CSV,HEADER MATCH)",
                        ct
                    );
                    await CopyText(reader, target, ct);
                }
                if (table == LocationVisitNames.Table && columns.Split(',').Contains("reuse_name") &&
                    await c.ExecuteScalarAsync<int>("SELECT count(*)::int FROM stage WHERE reuse_name", transaction: tx)
                        > LocationPlaceNames.MaximumPlaces)
                    return Results.BadRequest(new { error = "Archive exceeds the number of reusable place names." });
                if (table == "points")
                    await c.ExecuteAsync(
                        "UPDATE stage SET unit='steps' WHERE dataset='daily-summary' AND metric='totalSteps' AND unit<>'steps'",
                        transaction: tx
                    );
                if (table == "sources")
                {
                    await c.ExecuteAsync(
                        $"""
                        UPDATE stage SET backfill_day=start_day;
                        INSERT INTO sources({columns},base_url,secret,paused) SELECT {columns},
                        CASE kind WHEN 'garmin-file' THEN '' WHEN 'ha' THEN @ha WHEN 'weather' THEN 'https://archive-api.open-meteo.com'
                        WHEN 'air' THEN 'https://air-quality-api.open-meteo.com'
                        ELSE 'https://personal.connectapi.garmin.com' END,'',true FROM stage
                        """,
                        new { ha = cfg["HA_URL"] ?? "" },
                        tx
                    );
                }
                else if (table == "entry_types")
                {
                    await c.ExecuteAsync(
                        $"INSERT INTO entry_types({columns}) SELECT {columns} FROM stage ON CONFLICT DO NOTHING",
                        transaction: tx
                    );
                }
                else
                {
                    await c.ExecuteAsync(
                        $"INSERT INTO {table}({columns}) SELECT {columns} FROM stage ON CONFLICT DO NOTHING",
                        transaction: tx
                    );
                }
                await c.ExecuteAsync("DROP TABLE stage", transaction: tx);
            }
            await c.ExecuteAsync(
                "UPDATE sources SET live_enabled=true WHERE kind='ha' AND id=ANY(@liveSources)",
                new { liveSources },
                tx
            );
            foreach (var photo in photos)
                await MealPhotos.Restore(zip, photo, c, tx, ct);
            // Existing local deletion markers take precedence over an older imported archive.
            if (tables == LegacyTables)
                await c.ExecuteAsync(
                    "INSERT INTO experiment_protocols(experiment_id,version,definition,phases) SELECT * FROM legacy_experiment_protocols",
                    transaction: tx
                );
            await c.ExecuteAsync(
                $"""
                DELETE FROM entries e USING erased_entries x WHERE e.id=x.id;
                DELETE FROM analysis_experiments e USING erased_experiments x WHERE e.id=x.id;
                DELETE FROM points p USING excluded_days x WHERE p.source_id=x.source_id AND p.day=x.day;
                DELETE FROM nights n USING excluded_days x WHERE n.source_id=x.source_id AND n.day=x.day;
                DELETE FROM source_windows w USING excluded_days x WHERE w.source_id=x.source_id AND w.day=x.day;
                DELETE FROM raw_records r USING excluded_days x WHERE r.source_id=x.source_id AND r.day=x.day;
                DELETE FROM location_visit_names n USING erased_route_periods x
                    WHERE int8range(n.start_ms,greatest(n.end_ms,n.start_ms+1),'[)') && int8range(x.start_ms,x.end_ms,'[)')
                        OR (n.arrival_ms IS NOT NULL AND int8range(n.arrival_ms,greatest(n.departure_ms,n.arrival_ms+1),'[)')
                            && int8range(x.start_ms,x.end_ms,'[)'));
                DELETE FROM location_trip_modes m USING erased_route_periods x
                    WHERE int8range(m.start_ms,greatest(m.end_ms,m.start_ms+1),'[)') && int8range(x.start_ms,x.end_ms,'[)');
                DELETE FROM route_points p USING erased_route_periods x WHERE p.observed_ms>=x.start_ms AND p.observed_ms<x.end_ms;
                DELETE FROM google_timeline_records g USING erased_route_periods x
                    WHERE int8range(g.start_ms,greatest(g.end_ms,g.start_ms+1),'[)') && int8range(x.start_ms,x.end_ms,'[)');
                DELETE FROM {GoogleTimelineImport.Table} g USING {GoogleTimelineErasure.Table} x WHERE g.id=x.id;
                DELETE FROM {ManualLocationVisits.Table} v USING erased_manual_visits x WHERE v.id=x.id;
                WITH erased AS (DELETE FROM {ManualLocationVisits.Table} v USING erased_route_periods x
                    WHERE int8range(v.start_ms,greatest(v.end_ms,v.start_ms+1),'[)') && int8range(x.start_ms,x.end_ms,'[)') RETURNING v.id)
                INSERT INTO erased_manual_visits SELECT id FROM erased ON CONFLICT DO NOTHING;
                DELETE FROM {ManualLocationTrips.Table} t USING {ManualLocationTrips.ErasedTable} x WHERE t.id=x.id;
                WITH erased AS (DELETE FROM {ManualLocationTrips.Table} t USING erased_route_periods x
                    WHERE int8range(t.start_ms,t.end_ms,'[)') && int8range(x.start_ms,x.end_ms,'[)') RETURNING t.id)
                INSERT INTO {ManualLocationTrips.ErasedTable} SELECT id FROM erased ON CONFLICT DO NOTHING;
                DELETE FROM screen_intervals s USING erased_screen_periods x WHERE s.start_ms<x.end_ms AND s.end_ms>x.start_ms;
                """,
                transaction: tx
            );
            foreach (var period in await c.QueryAsync<RouteExclusion>(
                "SELECT id,start_ms AS StartMs,end_ms AS EndMs FROM erased_route_periods", transaction: tx))
                await privacy.Record(new Erasure(period.Id, null, "route", period.StartMs, period.EndMs));
            foreach (var period in await c.QueryAsync<RouteExclusion>(
                "SELECT id,start_ms AS StartMs,end_ms AS EndMs FROM erased_screen_periods", transaction: tx))
                await privacy.Record(new Erasure(period.Id, null, "screen", period.StartMs, period.EndMs));
            foreach (var id in await c.QueryAsync<Guid>("SELECT id FROM erased_manual_visits", transaction: tx))
                await privacy.Record(new Erasure(id, null, ManualLocationVisits.ErasureKind));
            foreach (var id in await c.QueryAsync<Guid>($"SELECT id FROM {ManualLocationTrips.ErasedTable}", transaction: tx))
                await privacy.Record(new Erasure(id, null, ManualLocationTrips.ErasureKind));
            foreach (var id in await c.QueryAsync<string>($"SELECT id FROM {GoogleTimelineErasure.Table}", transaction: tx))
                await privacy.Record(GoogleTimelineErasure.Marker(id));
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }
        catch (Exception e)
            when (e
                    is InvalidDataException
                        or EndOfStreamException
                        or JsonException
                        or PostgresException
                        or OverflowException
            )
        {
            return Results.BadRequest(
                new { error = "Archive rejected. Check the format and contents." }
            );
        }
    }
}
