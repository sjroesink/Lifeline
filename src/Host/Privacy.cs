using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Life;

record Erasure(Guid Id, DateOnly? Day, string? Kind = null, long? StartMs = null, long? EndMs = null, string? RecordId = null);

sealed class Privacy
{
    readonly string folder;

    public Privacy(IConfiguration cfg) =>
        folder = Directory
            .CreateDirectory(
                cfg["PRIVACY_DIRECTORY"]
                    ?? Path.Combine(
                        cfg["KEY_DIRECTORY"] ?? Path.Combine(AppContext.BaseDirectory, "keys"),
                        "privacy"
                    )
            )
            .FullName;

    public async Task Record(Erasure erasure)
    {
        // Persist intent before commit. Recovery may safely repeat an interrupted erasure.
        var key = erasure.Kind == GoogleTimelineErasure.Kind && GoogleTimelineErasure.IsFingerprint(erasure.RecordId)
            ? erasure.RecordId : erasure.Id.ToString("N");
        var target = Path.Combine(
            folder,
            key
                + "-"
                + (
                    erasure.Day?.ToString("yyyyMMdd")
                    ?? (
                        erasure.Kind switch
                        {
                            "experiment" => "experiment",
                            "photo" => "photo",
                            "route" => "route",
                            "screen" => "screen",
                            ManualLocationVisits.ErasureKind => ManualLocationVisits.ErasureKind,
                            ManualLocationTrips.ErasureKind => ManualLocationTrips.ErasureKind,
                            GoogleTimelineErasure.Kind => GoogleTimelineErasure.Kind,
                            _ => "entry",
                        }
                    )
                )
                + ".json"
        );
        if (File.Exists(target))
            return;
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (
                var stream = new FileStream(
                    temp,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            {
                await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(erasure));
                stream.Flush(true);
            }
            File.Move(temp, target, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public async Task Reapply(NpgsqlDataSource db)
    {
        await using var c = await db.OpenConnectionAsync();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            var erasure = JsonSerializer.Deserialize<Erasure>(await File.ReadAllTextAsync(file))
                ?? throw new InvalidDataException("Invalid erasure marker.");
            if (
                erasure.Kind is not (null or "photo" or "experiment" or "route" or "screen" or
                    ManualLocationVisits.ErasureKind or ManualLocationTrips.ErasureKind or GoogleTimelineErasure.Kind)
                || (erasure.Kind != null && erasure.Day != null)
                || (erasure.Kind is "route" or "screen" && !(erasure.StartMs < erasure.EndMs))
                || (erasure.Kind == GoogleTimelineErasure.Kind && !GoogleTimelineErasure.IsFingerprint(erasure.RecordId))
            )
                throw new InvalidDataException("This application cannot replay the stored erasure kind.");
            await using var tx = await c.BeginTransactionAsync();
            await Apply(c, tx, erasure);
            await tx.CommitAsync();
        }
    }

    internal static async Task Apply(NpgsqlConnection c, NpgsqlTransaction tx, Erasure erasure)
    {
        if (erasure.Kind == "screen")
        {
            await RouteTracks.Lock(c, tx);
            await c.ExecuteAsync("""
                INSERT INTO erased_screen_periods VALUES(@Id,@StartMs,@EndMs) ON CONFLICT DO NOTHING;
                DELETE FROM screen_intervals WHERE start_ms<@EndMs AND end_ms>@StartMs
                """, erasure, tx);
        }
        else if (erasure.Kind == "route")
        {
            await RouteTracks.Lock(c, tx);
            await c.ExecuteAsync($"""
                INSERT INTO erased_route_periods VALUES(@Id,@StartMs,@EndMs) ON CONFLICT DO NOTHING;
                DELETE FROM location_visit_names
                WHERE int8range(start_ms,greatest(end_ms,start_ms+1),'[)') && int8range(@StartMs,@EndMs,'[)')
                    OR (arrival_ms IS NOT NULL AND int8range(arrival_ms,greatest(departure_ms,arrival_ms+1),'[)')
                        && int8range(@StartMs,@EndMs,'[)'));
                DELETE FROM location_trip_modes
                WHERE int8range(start_ms,greatest(end_ms,start_ms+1),'[)') && int8range(@StartMs,@EndMs,'[)');
                DELETE FROM route_points WHERE observed_ms>=@StartMs AND observed_ms<@EndMs;
                DELETE FROM google_timeline_records
                WHERE int8range(start_ms,greatest(end_ms,start_ms+1),'[)') && int8range(@StartMs,@EndMs,'[)');
                WITH erased AS (DELETE FROM {ManualLocationVisits.Table}
                    WHERE {ManualLocationVisits.Range} && int8range(@StartMs,@EndMs,'[)') RETURNING id)
                INSERT INTO erased_manual_visits SELECT id FROM erased ON CONFLICT DO NOTHING;
                WITH erased AS (DELETE FROM {ManualLocationTrips.Table}
                    WHERE {ManualLocationTrips.Range} && int8range(@StartMs,@EndMs,'[)') RETURNING id)
                INSERT INTO {ManualLocationTrips.ErasedTable} SELECT id FROM erased ON CONFLICT DO NOTHING
                """, erasure, tx);
        }
        else if (erasure.Kind == ManualLocationVisits.ErasureKind)
        {
            await RouteTracks.Lock(c, tx);
            await c.ExecuteAsync($"""
                INSERT INTO erased_manual_visits VALUES(@Id) ON CONFLICT DO NOTHING;
                DELETE FROM {ManualLocationVisits.Table} WHERE id=@Id
                """, erasure, tx);
        }
        else if (erasure.Kind == GoogleTimelineErasure.Kind)
        {
            await RouteTracks.Lock(c, tx);
            await c.ExecuteAsync($"""
                INSERT INTO {GoogleTimelineErasure.Table} VALUES(@RecordId) ON CONFLICT DO NOTHING;
                DELETE FROM {GoogleTimelineImport.Table} WHERE id=@RecordId
                """, erasure, tx);
        }
        else if (erasure.Kind == ManualLocationTrips.ErasureKind)
        {
            await RouteTracks.Lock(c, tx);
            await c.ExecuteAsync($"""
                INSERT INTO {ManualLocationTrips.ErasedTable} VALUES(@Id) ON CONFLICT DO NOTHING;
                DELETE FROM {ManualLocationTrips.Table} WHERE id=@Id
                """, erasure, tx);
        }
        else if (erasure.Kind == "photo")
        {
            await c.ExecuteAsync(
                "INSERT INTO erased_photos VALUES(@id) ON CONFLICT DO NOTHING; DELETE FROM meal_photos WHERE id=@id",
                erasure,
                tx
            );
        }
        else if (erasure.Kind == "experiment")
        {
            await c.ExecuteAsync(
                """
                INSERT INTO erased_experiments VALUES(@id) ON CONFLICT DO NOTHING;
                DELETE FROM analysis_experiments WHERE id=@id
                """,
                erasure,
                tx
            );
        }
        else if (erasure.Day is null)
        {
            await c.ExecuteAsync(
                """
                INSERT INTO erased_entries VALUES(@id) ON CONFLICT DO NOTHING;
                DELETE FROM entries WHERE id=@id
                """,
                erasure,
                tx
            );
        }
        else
        {
            await c.ExecuteAsync(
                """
                INSERT INTO excluded_days VALUES(@id,@day) ON CONFLICT DO NOTHING;
                DELETE FROM sync_jobs WHERE source_id=@id AND day=@day;
                DELETE FROM source_windows WHERE source_id=@id AND day=@day;
                DELETE FROM raw_records WHERE source_id=@id AND day=@day;
                DELETE FROM points WHERE source_id=@id AND day=@day;
                DELETE FROM nights WHERE source_id=@id AND day=@day
                """,
                erasure,
                tx
            );
        }
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/deletions", async (Erasure erasure, NpgsqlDataSource db, Privacy privacy) =>
        {
            if (erasure.Day == null || erasure.Kind != null || erasure.StartMs != null || erasure.EndMs != null || erasure.RecordId != null)
                throw new ArgumentException("Select a source and day.");
            await using var c = await db.OpenConnectionAsync();
            await using var tx = await c.BeginTransactionAsync();
            if (
                await c.QuerySingleOrDefaultAsync<Guid?>(
                    "SELECT id FROM sources WHERE id=@id FOR UPDATE",
                    erasure,
                    tx
                ) == null
            )
                return Results.NotFound();
            await privacy.Record(erasure);
            await Apply(c, tx, erasure);
            await tx.CommitAsync();
            return Results.NoContent();
        });
    }
}
