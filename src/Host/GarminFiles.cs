using System.Data;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Life;

static class GarminFiles
{
    const long MaxUpload = 1024L * 1024 * 1024;
    internal static readonly Guid SourceId = new("28c57224-0ded-497c-8df1-d030a294dfee");

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/garmin-files/{operation}", Handle)
            .WithBinaryBody("application/octet-stream", "application/zip")
            .WithMatchHeader("Import requires the quoted digest of the previewed file.", required: false)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxUpload));
        api.MapGet("/activities", (DateOnly day, NpgsqlDataSource db, TimeZoneInfo zone) =>
            Database.List(
                db,
                """
                SELECT source_id AS source,label,observed_at AS "observedAt",sport,duration,distance,overlap
                FROM garmin_activities WHERE observed_at>=@start AND observed_at<@end ORDER BY observed_at
                """,
                new
                {
                    start = Database.Midnight(day, zone),
                    end = Database.Midnight(day.AddDays(1), zone),
                }
            )
        );
    }

    static FileStream Temporary() =>
        new(
            Path.GetTempFileName(),
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None,
            65536,
            FileOptions.DeleteOnClose
        );

    static async Task<IResult> Handle(
        string operation,
        HttpRequest request,
        NpgsqlDataSource db,
        TimeZoneInfo zone,
        CancellationToken ct
    )
    {
        if (operation is not ("preview" or "import"))
            return Results.NotFound();
        bool apply = operation == "import";
        bool archive = request.ContentType == "application/zip";
        if (!archive && request.ContentType != "application/octet-stream")
            return Results.StatusCode(415);
        await using var upload = Temporary();
        await request.Body.CopyToAsync(upload, ct);
        upload.Position = 0;
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(upload, ct));
        if (apply && request.Headers.IfMatch.ToString() != $"\"{digest}\"")
            return Results.BadRequest(
                new { error = "Preview the selected file before importing it." }
            );
        upload.Position = 0;
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var seen = new HashSet<string>();
        int recognized = 0,
            unsupported = 0,
            duplicates = 0,
            eligibleDays = 0,
            excludedDays = 0,
            invalid = 0,
            entries = 0;
        long expanded = 0;
        if (apply)
        {
            await c.ExecuteAsync(
                """
                INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,paused)
                VALUES(@id,'garmin-file','Garmin FIT','','','',1440,current_date,current_date,true)
                ON CONFLICT(id) DO NOTHING;
                SELECT id FROM sources WHERE id=@id FOR UPDATE
                """,
                new { id = SourceId },
                tx
            );
        }
        try
        {
            if (archive)
                await Walk(upload, 0);
            else if (upload.Length <= 64L * 1024 * 1024)
                await ReadFit(upload);
            else
                throw new InvalidDataException("A single FIT file exceeds 64 MiB.");
            if (apply && eligibleDays > 0)
            {
                await c.ExecuteAsync(
                    "UPDATE sources SET last_success=now() WHERE id=@id",
                    new { id = SourceId },
                    tx
                );
                await tx.CommitAsync(ct);
            }
            return Results.Ok(
                new
                {
                    digest,
                    recognized,
                    unsupported,
                    duplicates,
                    eligibleDays,
                    excludedDays,
                    invalid,
                }
            );
        }
        catch (InvalidDataException e)
        {
            return Results.BadRequest(new { error = e.Message });
        }

        async Task Walk(Stream stream, int depth)
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
            foreach (var item in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (++entries > 50_000)
                    throw new InvalidDataException("Too many archive entries.");
                if (item.Name.Length == 0)
                    continue;
                var name = item.FullName.Replace('\\', '/');
                var nested =
                    depth == 0
                    && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    && (
                        name.Contains("Uploaded-Files", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("UploadedFiles", StringComparison.OrdinalIgnoreCase)
                    );
                if (!nested && !name.EndsWith(".fit", StringComparison.OrdinalIgnoreCase))
                {
                    unsupported++;
                    continue;
                }
                long limit = nested ? MaxUpload : 64L * 1024 * 1024;
                if (item.Length > limit || (expanded += item.Length) > 4 * MaxUpload)
                    throw new InvalidDataException("Archive expansion limit exceeded.");
                await using var copy = Temporary();
                await using (var content = item.Open())
                {
                    var buffer = new byte[65536];
                    int count;
                    while ((count = await content.ReadAsync(buffer, ct)) > 0)
                    {
                        if (copy.Length + count > item.Length)
                            throw new InvalidDataException("Invalid compressed size.");
                        await copy.WriteAsync(buffer.AsMemory(0, count), ct);
                    }
                }
                copy.Position = 0;
                if (nested)
                    await Walk(copy, depth + 1);
                else
                    await ReadFit(copy);
            }
        }

        async Task ReadFit(Stream stream)
        {
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
            if (!seen.Add(hash))
            {
                duplicates++;
                return;
            }
            stream.Position = 0;
            List<Point> points;
            try
            {
                points = FitMeasurements.Read(stream, ct);
            }
            catch (Exception e)
                when (e
                        is InvalidDataException
                            or Dynastream.Fit.FitException
                            or EndOfStreamException
                )
            {
                invalid++;
                return;
            }
            if (points.Count == 0)
            {
                unsupported++;
                return;
            }
            recognized++;
            var alreadyImported = true;
            foreach (
                var group in points.GroupBy(p =>
                    DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(p.At, zone))
                )
            )
            {
                var args = new
                {
                    id = SourceId,
                    day = group.Key,
                    hash,
                };
                if (
                    await c.ExecuteScalarAsync<bool>(
                        "SELECT EXISTS(SELECT FROM excluded_days WHERE source_id=@id AND day=@day)",
                        args,
                        tx
                    )
                )
                {
                    excludedDays++;
                    alreadyImported = false;
                    continue;
                }
                if (
                    await c.ExecuteScalarAsync<bool>(
                        "SELECT EXISTS(SELECT FROM raw_records WHERE source_id=@id AND day=@day AND dataset='fit-v1' AND hash=@hash)",
                        args,
                        tx
                    )
                )
                    continue;
                alreadyImported = false;
                eligibleDays++;
                if (!apply)
                    continue;
                var payload = JsonSerializer.Serialize(
                    group.DistinctBy(p => (p.Metric, p.At)),
                    Database.Json
                );
                await c.ExecuteAsync(
                    """
                    INSERT INTO raw_records(source_id,dataset,day,hash,payload) VALUES(@id,'fit-v1',@day,@hash,CAST(@payload AS jsonb));
                    INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit)
                    SELECT @id,'fit-v1',@day,metric,at,value,state,unit FROM jsonb_to_recordset(CAST(@payload AS jsonb))
                      AS p(metric text,at timestamptz,value float8,state text,unit text)
                    ON CONFLICT DO NOTHING;
                    INSERT INTO source_windows(source_id,dataset,day,record_count)
                    SELECT @id,'fit-v1',@day,count(*) FROM points WHERE source_id=@id AND dataset='fit-v1' AND day=@day
                    ON CONFLICT(source_id,dataset,day) DO UPDATE SET record_count=excluded.record_count,received_at=now()
                    """,
                    new
                    {
                        id = SourceId,
                        day = group.Key,
                        hash,
                        payload,
                    },
                    tx
                );
            }
            if (alreadyImported)
                duplicates++;
        }
    }
}
