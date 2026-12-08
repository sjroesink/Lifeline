using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;

namespace Life;

sealed class SyncWorker(
    NpgsqlDataSource db,
    SourceReader reader,
    TimeZoneInfo zone,
    ILogger<SyncWorker> log
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;
            try
            {
                worked = await RunOne(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                log.LogWarning("Synchronization interrupted: {Class}", e.GetType().Name);
            }
            await Task.Delay(
                worked ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(10),
                stoppingToken
            );
        }
    }

    internal async Task<bool> RunOne(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, zone));
        var archiveThrough = Weather.ArchiveEligibleThrough(now, zone);
        await using var c = await db.OpenConnectionAsync(ct);
        await ScheduleMissedDays(c, today, ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var s = await c.QuerySingleOrDefaultAsync<SourceRow>(
            $"""
            SELECT id,kind,base_url AS BaseUrl,
              CASE WHEN kind IN ('garmin','garmin-extra') THEN (SELECT secret FROM garmin_account)
                   WHEN kind='ha' THEN {HomeAccount.EffectiveSecret} ELSE s.secret END AS secret,
              entity,interval_minutes AS IntervalMinutes,failures,h.attribute_name AS Attribute,h.unit_attribute AS UnitAttribute,h.fixed_unit AS FixedUnit
            FROM sources s LEFT JOIN home_attributes h ON h.source_id=s.id WHERE NOT paused AND next_run<=now()
              AND EXISTS(SELECT FROM sync_jobs j WHERE j.source_id=s.id AND j.due_at<=now()
                  AND (s.kind<>'weather' OR j.day<=@archiveThrough))
            ORDER BY last_success NULLS FIRST FOR UPDATE OF s SKIP LOCKED LIMIT 1
            """,
            new { archiveThrough }, tx
        );
        if (s == null)
        {
            await tx.CommitAsync(ct);
            return false;
        }
        var day = DateOnly.Parse(
            await c.QuerySingleAsync<string>(
                """
                SELECT day::text FROM sync_jobs WHERE source_id=@id AND due_at<=now()
                  AND (@kind<>'weather' OR day<=@archiveThrough) ORDER BY day DESC LIMIT 1
                """,
                new { s.Id, s.Kind, archiveThrough },
                tx
            )
        );
        List<Batch> batches;
        try
        {
            var earlierEntities = s.Kind == "ha" ? (await c.QueryAsync<HomeEntityPeriod>(
                "SELECT until_at AS until,entity FROM home_entity_periods WHERE source_id=@id ORDER BY until_at", s, tx)).AsList() : null;
            batches = await reader.Fetch(s, day, ct, earlierEntities);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            var issue = e as SourceProblem;
            var error = issue?.Message
                ?? "Source retrieval or parsing failed (" + e.GetType().Name + ").";
            var delay = issue?.RetryDelay
                ?? TimeSpan.FromSeconds(
                    Math.Min(3600, 30 * Math.Pow(2, Math.Min(8, s.Failures)))
                        + Random.Shared.Next(8)
                );
            if (delay < TimeSpan.FromSeconds(1))
                delay = TimeSpan.FromSeconds(1);
            var global =
                issue?.Authentication == true
                || issue?.RetryDelay != null
                || issue?.Message.Contains("HTTP 429") == true;
            await c.ExecuteAsync(
                """
                UPDATE sources SET last_error=@error,failures=failures+1,paused=@pause,next_run=now()+@globalDelay WHERE id=@id;
                UPDATE sync_jobs SET due_at=now()+@delay,last_error=@error WHERE source_id=@id AND day=@day
                """,
                new
                {
                    s.Id,
                    error,
                    pause = issue?.Authentication ?? false,
                    delay,
                    day,
                    globalDelay = global ? delay : TimeSpan.Zero,
                },
                tx
            );
            await tx.CommitAsync(ct);
            return true;
        }
        if (s.Kind == "weather" && day >= Weather.ArchiveGraceStart(archiveThrough)
            && Weather.ArchiveIncomplete(batches.Single()))
        {
            // ERA5 can serve an HTTP 200 response with nulls while the newest run is still publishing.
            await c.ExecuteAsync("""
                UPDATE sync_jobs SET due_at=now()+interval '3 hours',last_error=NULL WHERE source_id=@id AND day=@day
                """, new { s.Id, day }, tx);
            await tx.CommitAsync(ct);
            return true;
        }
        foreach (var group in batches.GroupBy(batch => batch.Dataset))
        {
            var total = group.Sum(batch => batch.Points.Count + (batch.Night == null ? 0 : 1));
            foreach (var batch in group)
                await Store(c, tx, s, day, batch, windowRecords: total);
        }
        var age = today.DayNumber - day.DayNumber;
        var next =
            age == 0 ? TimeSpan.FromMinutes(s.IntervalMinutes)
            : age < 7 ? TimeSpan.FromHours(6)
            : age < 30 ? TimeSpan.FromDays(7)
            : TimeSpan.FromDays(36500);
        await c.ExecuteAsync(
            """
            UPDATE sync_jobs SET due_at=now()+@next,last_error=NULL WHERE source_id=@id AND day=@day;
            UPDATE sources SET last_success=now(),next_run=now(),last_error=NULL,failures=0 WHERE id=@id
            """,
            new
            {
                s.Id,
                day,
                next,
            },
            tx
        );
        await tx.CommitAsync(ct);
        return true;
    }

    static async Task ScheduleMissedDays(NpgsqlConnection c, DateOnly today, CancellationToken ct)
    {
        await using var tx = await c.BeginTransactionAsync(ct);
        var ids = (
            await c.QueryAsync<Guid>(
                """
                SELECT id FROM sources WHERE NOT paused AND kind<>'garmin-file' AND backfill_day<=@today
                ORDER BY id FOR UPDATE SKIP LOCKED
                """,
                new { today },
                tx
            )
        ).ToArray();
        if (ids.Length > 0)
            await c.ExecuteAsync(
                """
                INSERT INTO sync_jobs(source_id,day)
                SELECT s.id,s.backfill_day+n FROM sources s
                CROSS JOIN LATERAL generate_series(0,@today::date-s.backfill_day) n
                WHERE s.id=ANY(@ids) AND NOT EXISTS(
                    SELECT FROM excluded_days x WHERE x.source_id=s.id AND x.day=s.backfill_day+n
                ) ON CONFLICT DO NOTHING;
                UPDATE sources SET backfill_day=@today::date+1 WHERE id=ANY(@ids)
                """,
                new { ids, today },
                tx
            );
        await tx.CommitAsync(ct);
    }

    internal static async Task Store(
        NpgsqlConnection c,
        NpgsqlTransaction tx,
        SourceRow source,
        DateOnly day,
        Batch batch,
        bool completeWindow = true,
        int? windowRecords = null
    )
    {
        var raw = batch.Raw.GetRawText();
        var args = new
        {
            source.Id,
            day,
            batch.Dataset,
            raw,
            hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))),
        };
        if (batch.Dataset == "history")
        {
            await c.ExecuteAsync(
                """
                INSERT INTO raw_records(source_id,dataset,day,hash,payload)
                SELECT @id,@dataset,@day,encode(sha256(convert_to(item::text,'UTF8')),'hex'),item
                FROM jsonb_array_elements(CAST(@raw AS jsonb)) item ON CONFLICT DO NOTHING
                """,
                args,
                tx
            );
        }
        else
        {
            await c.ExecuteAsync(
                """
                INSERT INTO raw_records(source_id,dataset,day,hash,payload) VALUES(@id,@dataset,@day,@hash,CAST(@raw AS jsonb))
                ON CONFLICT (source_id,dataset,day,hash) DO UPDATE SET received_at=now() WHERE excluded.dataset='activities'
                """,
                args,
                tx
            );
        }
        if (
            source.Kind is "weather" or "air"
            || (source.Kind is "garmin" or "garmin-extra"
                && (batch.Points.Count > 0 || batch.Night != null || batch.Dataset == "activities"))
        )
            await c.ExecuteAsync(
                "DELETE FROM points WHERE source_id=@id AND dataset=@dataset AND day=@day",
                args,
                tx
            );
        if (batch.Points.Count > 0)
            await c.ExecuteAsync(
                """
                INSERT INTO points VALUES(@id,@dataset,@day,@metric,@at,@value,@state,@unit)
                ON CONFLICT(source_id,dataset,day,metric,observed_at) DO UPDATE SET value=excluded.value,state=excluded.state,unit=excluded.unit
                """,
                batch.Points.Select(p => new
                {
                    source.Id,
                    batch.Dataset,
                    day,
                    p.Metric,
                    p.At,
                    p.Value,
                    p.State,
                    p.Unit,
                }),
                tx
            );
        if (batch.Night is Night n)
            await c.ExecuteAsync(
                """
                INSERT INTO nights VALUES(@id,@day,@start,@end,@seconds,@score)
                ON CONFLICT(source_id,day) DO UPDATE SET start_at=excluded.start_at,end_at=excluded.end_at,seconds=excluded.seconds,score=excluded.score
                """,
                new
                {
                    source.Id,
                    day,
                    n.Start,
                    n.End,
                    n.Seconds,
                    n.Score,
                },
                tx
            );
        if (!completeWindow)
            return;
        var activityList = source.Kind == "garmin-extra" && batch.Dataset == "activities";
        if (activityList)
            await c.ExecuteAsync(
                "DELETE FROM source_windows WHERE source_id=@id AND day=@day AND dataset='activities'",
                args,
                tx
            );
        await c.ExecuteAsync(
            """
            INSERT INTO source_windows(source_id,dataset,day,record_count) VALUES(@id,@dataset,@day,@count)
            ON CONFLICT(source_id,dataset,day) DO UPDATE SET received_at=now(),record_count=excluded.record_count
            """,
            new
            {
                source.Id,
                dataset = activityList ? GarminExtra.VerifiedActivityWindow : batch.Dataset,
                day,
                count = windowRecords ?? (batch.Points.Count + (batch.Night == null ? 0 : 1)),
            },
            tx
        );
    }
}
