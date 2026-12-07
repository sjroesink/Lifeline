using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace Life;

record SourceInput(
    string Kind,
    string Label,
    string? Token,
    string Entity,
    DateOnly StartDay,
    int IntervalMinutes,
    string? Attribute = null,
    string? UnitAttribute = null,
    string? FixedUnit = null
);

record SourceAction(
    string Action,
    DateOnly? Day = null,
    string? Token = null,
    string? Entity = null,
    DateOnly? From = null,
    DateOnly? To = null,
    string? ExpectedEntity = null,
    DateTimeOffset? EffectiveAt = null
);

record DiscoverInput(string Token);
record IntervalUpdate(int Minutes, int ExpectedMinutes);

record SourceRow(
    Guid Id,
    string Kind,
    string BaseUrl,
    string Secret,
    string Entity,
    int IntervalMinutes,
    int Failures,
    string? Attribute = null,
    string? UnitAttribute = null,
    string? FixedUnit = null
);

static class Sources
{
    static async Task<IResult> ChangeInterval(Guid id, IntervalUpdate input, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        if (input.Minutes is < 1 or > 10080 || input.ExpectedMinutes is < 1 or > 10080)
            throw new ArgumentException("Choose a refresh interval between 1 and 10080 minutes.");
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        var source = await connection.QuerySingleOrDefaultAsync<IntervalSource>(new CommandDefinition(
            "SELECT kind,interval_minutes AS minutes FROM sources WHERE id=@id FOR UPDATE", new { id }, tx, cancellationToken: ct));
        if (source == null) return Results.NotFound();
        if (source.Kind == "garmin-file") throw new ArgumentException("File imports have no refresh interval.");
        if (source.Minutes != input.Minutes)
        {
            if (source.Minutes != input.ExpectedMinutes)
                return Results.Conflict(new { error = "The refresh interval changed. Reload the source settings." });
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
            await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE sources SET interval_minutes=@minutes WHERE id=@id;
                UPDATE sync_jobs SET due_at=greatest(now(),due_at+make_interval(mins=>@delta))
                WHERE source_id=@id AND day=@today AND last_error IS NULL AND due_at>now()
                    AND EXISTS(SELECT FROM source_windows WHERE source_id=@id AND day=@today AND dataset<>'live');
                """, new { id, input.Minutes, today, delta = input.Minutes - source.Minutes }, tx, cancellationToken: ct));
        }
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    sealed record IntervalSource(string Kind, int Minutes);

    static bool UsesGarminAccount(string kind) => kind is "garmin" or "garmin-extra";

    static string ProtectKey(IDataProtectionProvider keys, string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 8192)
            throw new ArgumentException("Enter a valid credential.");
        return keys.CreateProtector("source-credentials").Protect(token.Trim());
    }

    const string SaveGarminKey = """
        INSERT INTO garmin_account(secret) VALUES(@secret)
        ON CONFLICT(singleton) DO UPDATE SET secret=EXCLUDED.secret
        """;

    internal static string HomeUrl(IConfiguration cfg)
    {
        if (
            !Uri.TryCreate(cfg["HA_URL"], UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.UserInfo)
        )
            throw new ArgumentException("Configure HA_URL on the server first.");
        return uri.AbsoluteUri.TrimEnd('/');
    }

    internal static void CheckEntity(string entity)
    {
        if (!Regex.IsMatch(entity ?? "", @"\A[a-z0-9_]+[.][a-z0-9_]+\z"))
            throw new ArgumentException("Select a valid entity.");
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/garmin/account", async (NpgsqlDataSource db) =>
        {
            await using var c = await db.OpenConnectionAsync();
            return new GarminAccountStatus(await c.ExecuteScalarAsync<bool>(
                "SELECT EXISTS(SELECT FROM garmin_account)"));
        });
        api.MapPut(
            "/garmin/account",
            async (DiscoverInput input, NpgsqlDataSource db, IDataProtectionProvider keys) =>
            {
                var secret = ProtectKey(keys, input.Token);
                await using var c = await db.OpenConnectionAsync();
                await c.ExecuteAsync(SaveGarminKey, new { secret });
                return Results.NoContent();
            }
        ).Produces(204).Produces(400);
        api.MapGet("/connections", (NpgsqlDataSource db, TimeZoneInfo zone) =>
        {
            var archiveThrough = Weather.ArchiveEligibleThrough(DateTime.UtcNow, zone);
            return Database.List(
                db,
                """
                SELECT id,kind,label,entity,h.attribute_name AS attribute,h.unit_attribute AS "unitAttribute",h.fixed_unit AS "fixedUnit",
                  coalesce((SELECT jsonb_agg(jsonb_build_object('until',p.until_at,'entity',p.entity) ORDER BY p.until_at)
                    FROM home_entity_periods p WHERE p.source_id=s.id),'[]') AS "earlierEntities",
                  paused,interval_minutes AS "intervalMinutes",last_success AS "lastSuccess",
                  last_error AS "lastError",next_run AS "nextRun",start_day AS "startDay",
                  live_enabled AS "liveEnabled",live_status AS "liveStatus",live_received_at AS "liveReceivedAt",
                  (SELECT count(*) FROM sync_jobs j WHERE j.source_id=s.id AND j.due_at<=now()
                    AND (s.kind<>'weather' OR j.day<=@archiveThrough)) pending,
                  (SELECT count(*) FROM sync_jobs j WHERE j.source_id=s.id AND s.kind='weather'
                    AND (j.day>@archiveThrough OR (j.day>=@graceStart AND j.due_at>now() AND j.last_error IS NULL
                      AND NOT EXISTS(SELECT FROM source_windows w WHERE w.source_id=s.id AND w.day=j.day AND w.record_count>0)))) AS "waitingForArchive",
                  (SELECT min(day) FROM source_windows w WHERE w.source_id=s.id AND record_count>0) oldest
                FROM sources s LEFT JOIN home_attributes h ON h.source_id=s.id ORDER BY label
                """, new { archiveThrough, graceStart = Weather.ArchiveGraceStart(archiveThrough) }
            );
        }).Produces<SourceStatus[]>();
        api.MapPost(
            "/connections/discover",
            async (
                DiscoverInput input,
                IConfiguration cfg,
                IHttpClientFactory clients,
                CancellationToken ct
            ) =>
            {
                using var req = new HttpRequestMessage(
                    HttpMethod.Get,
                    HomeUrl(cfg) + "/api/states"
                );
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", input.Token);
                try
                {
                    using var response = await clients.CreateClient("sources").SendAsync(req, ct);
                    if (!response.IsSuccessStatusCode)
                        return HomeFields.UpstreamFailure(response.StatusCode);
                    var items = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                    return Results.Ok(
                        items
                            .EnumerateArray()
                            .Select(e => new
                            {
                                id = e.GetProperty("entity_id").GetString(),
                                unit = e.GetProperty("attributes").String("unit_of_measurement"),
                            })
                            .ToArray()
                    );
                }
                catch (HttpRequestException)
                {
                    return Results.BadRequest(new { error = "Home Assistant is unavailable." });
                }
            }
        );
        api.MapPost("/connections/home-preview", HomeFields.Preview).Produces<HomeFields.PreviewResult>().Produces(400);
        api.MapPost(
            "/connections",
            async (
                SourceInput input,
                NpgsqlDataSource db,
                IConfiguration cfg,
                IDataProtectionProvider keys,
                TimeZoneInfo zone
            ) =>
            {
                var today = DateOnly.FromDateTime(
                    TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone)
                );
                var environment = input.Kind is "weather" or "air";
                if (
                    input.Kind is not ("garmin" or "garmin-extra" or "ha" or "weather" or "air")
                    || (input.Kind == "ha" && string.IsNullOrWhiteSpace(input.Token))
                    || string.IsNullOrWhiteSpace(input.Label)
                    || input.Label.Length > 100
                    || input.StartDay.Year < 1990
                    || input.StartDay > today
                    || input.IntervalMinutes is < 1 or > 10080
                )
                    throw new ArgumentException(
                        "Check the source, credential, start date and interval."
                    );
                var url = input.Kind switch
                {
                    "ha" => HomeUrl(cfg),
                    "weather" => "https://archive-api.open-meteo.com",
                    "air" => "https://air-quality-api.open-meteo.com",
                    _ => "https://personal.connectapi.garmin.com",
                };
                if (input.Kind == "ha")
                    CheckEntity(input.Entity);
                HomeFields.Validate(input.Kind, input.Attribute, input.UnitAttribute, input.FixedUnit);
                if (input.Kind == "garmin-extra" && !GarminExtra.Datasets.Contains(input.Entity))
                    throw new ArgumentException("Select a Garmin dataset.");
                var id = Guid.NewGuid();
                var secret = input.Kind == "ha" ? ProtectKey(keys, input.Token) : "";
                await using var c = await db.OpenConnectionAsync();
                await using var tx = await c.BeginTransactionAsync();
                if (UsesGarminAccount(input.Kind))
                {
                    // Older clients submit a key with the first source.
                    if (!string.IsNullOrWhiteSpace(input.Token))
                        await c.ExecuteAsync(
                            "INSERT INTO garmin_account(secret) VALUES(@credential) ON CONFLICT DO NOTHING",
                            new { credential = ProtectKey(keys, input.Token) },
                            tx
                        );
                    var credential = await c.QuerySingleOrDefaultAsync<string>(
                        "SELECT secret FROM garmin_account FOR UPDATE",
                        transaction: tx
                    );
                    if (credential == null)
                        return Results.Conflict(
                            new { error = "Save the Garmin account key first." }
                        );
                    if (
                        !string.IsNullOrWhiteSpace(input.Token)
                        && keys.CreateProtector("source-credentials").Unprotect(credential)
                            != input.Token.Trim()
                    )
                        return Results.Conflict(
                            new { error = "Use account settings to replace the Garmin key." }
                        );
                    if (
                        await c.ExecuteScalarAsync<bool>(
                            "SELECT EXISTS(SELECT FROM sources WHERE kind=@kind AND (kind='garmin' OR entity=@entity))",
                            new { input.Kind, input.Entity },
                            tx
                        )
                    )
                        return Results.Conflict(
                            new { error = "This Garmin dataset is already configured." }
                        );
                }
                var ok = await c.ExecuteAsync(
                    """
                    INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day)
                    VALUES(@id,@kind,@label,@url,@secret,@entity,@intervalMinutes,@startDay,@today::date+1) ON CONFLICT DO NOTHING
                    """,
                    new
                    {
                        id,
                        input.Kind,
                        input.Label,
                        url,
                        secret,
                        entity = environment
                            ? Weather.Location(input.Entity ?? "")
                            : input.Entity ?? "",
                        input.IntervalMinutes,
                        input.StartDay,
                        today,
                    },
                    tx
                );
                if (ok == 0)
                    return Results.Conflict(new { error = "A Garmin connection already exists." });
                if (input.Attribute != null)
                    await c.ExecuteAsync(
                        "INSERT INTO home_attributes(source_id,attribute_name,unit_attribute,fixed_unit) VALUES(@id,@attribute,@unitAttribute,@fixedUnit)",
                        new { id, input.Attribute, input.UnitAttribute, fixedUnit = input.FixedUnit?.Trim() ?? "" }, tx);
                await c.ExecuteAsync(
                    """
                    INSERT INTO sync_jobs(source_id,day)
                    SELECT @id,CAST(@today AS date)-n FROM generate_series(0,CAST(@today AS date)-CAST(@startDay AS date)) n
                    """,
                    new
                    {
                        id,
                        today,
                        input.StartDay,
                    },
                    tx
                );
                await tx.CommitAsync();
                return Results.Ok(new { id });
            }
        );
        api.MapPut("/connections/{id:guid}/interval", ChangeInterval)
            .Produces(204).Produces(400).Produces(404).Produces(409);
        api.MapPost(
            "/connections/{id:guid}/sync",
            async (
                Guid id,
                SourceAction input,
                NpgsqlDataSource db,
                IDataProtectionProvider keys,
                TimeZoneInfo zone
            ) =>
            {
                await using var c = await db.OpenConnectionAsync();
                await using var tx = await c.BeginTransactionAsync();
                var kind = await c.QuerySingleOrDefaultAsync<string>(
                    "SELECT kind FROM sources WHERE id=@id FOR UPDATE",
                    new { id },
                    tx
                );
                if (kind == null)
                    return Results.NotFound();
                if (kind == "garmin-file")
                    return Results.BadRequest(
                        new { error = "File imports are managed through the archive importer." }
                    );
                switch (input.Action)
                {
                    case "live-on":
                    case "live-off":
                        if (kind != "ha")
                            throw new ArgumentException(
                                "Live updates require a Home Assistant entity."
                            );
                        bool enabled = input.Action == "live-on";
                        await c.ExecuteAsync(
                            "UPDATE sources SET live_enabled=@enabled,live_status=@status WHERE id=@id",
                            new
                            {
                                id,
                                enabled,
                                status = enabled ? "connecting" : "off",
                            },
                            tx
                        );
                        break;
                    case "pause":
                        await c.ExecuteAsync(
                            "UPDATE sources SET paused=true WHERE id=@id",
                            new { id },
                            tx
                        );
                        break;
                    case "rotate":
                        var secret = ProtectKey(keys, input.Token);
                        if (UsesGarminAccount(kind))
                        {
                            await c.ExecuteAsync(SaveGarminKey, new { secret }, tx);
                            secret = "";
                        }
                        await c.ExecuteAsync(
                            "UPDATE sources SET secret=@secret,paused=false,failures=0,last_error=NULL,next_run=now() WHERE id=@id",
                            new { id, secret },
                            tx
                        );
                        break;
                    case "rename":
                        if (kind != "ha")
                            throw new ArgumentException(
                                "This action requires a Home Assistant entity."
                            );
                        CheckEntity(input.Entity!);
                        var current = await c.QuerySingleAsync<string>("SELECT entity FROM sources WHERE id=@id", new { id }, tx);
                        if (input.ExpectedEntity != null && input.ExpectedEntity != current)
                            return Results.Conflict(new { error = "The entity was changed. Reload the source." });
                        if (input.Entity == current) break;
                        if (input.EffectiveAt is { } time)
                        {
                            var until = time.UtcDateTime;
                            if (until.Year < 1990 || until > DateTime.UtcNow || await c.ExecuteScalarAsync<bool>(
                                "SELECT EXISTS(SELECT FROM home_entity_periods WHERE source_id=@id AND until_at>=@until)",
                                new { id, until }, tx))
                                throw new ArgumentException("Choose a past change time after the last recorded change.");
                            await c.ExecuteAsync("INSERT INTO home_entity_periods(source_id,until_at,entity) VALUES(@id,@until,@current)",
                                new { id, until, current }, tx);
                        }
                        await c.ExecuteAsync(
                            "UPDATE sources SET entity=@entity,live_status=CASE WHEN live_enabled THEN 'connecting' ELSE 'off' END WHERE id=@id",
                            new { id, input.Entity },
                            tx
                        );
                        break;
                    case "extend-history":
                        if (input.From is not DateOnly earlier || earlier.Year < 1990 ||
                            earlier > DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone)))
                            throw new ArgumentException("Select a valid historical start date.");
                        var previous = DateOnly.ParseExact(await c.QuerySingleAsync<string>(
                            "SELECT start_day::text FROM sources WHERE id=@id", new { id }, tx),
                            "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                        var added = 0;
                        if (earlier < previous)
                        {
                            added = await c.ExecuteAsync(
                                """
                                INSERT INTO sync_jobs(source_id,day)
                                SELECT @id,@earlier::date+n FROM generate_series(0,@previous::date-@earlier::date-1) n
                                WHERE NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=@id AND x.day=@earlier::date+n)
                                ON CONFLICT(source_id,day) DO NOTHING
                                """, new { id, earlier, previous }, tx);
                            await c.ExecuteAsync("UPDATE sources SET start_day=@earlier WHERE id=@id",
                                new { id, earlier }, tx);
                        }
                        await tx.CommitAsync();
                        return Results.Ok(new { startDay = earlier < previous ? earlier : previous, queued = added });
                    case "sync-range":
                        if (input.From is not DateOnly from || input.To is not DateOnly to)
                            throw new ArgumentException("Select the first and last sync dates.");
                        PeriodReports.ValidateRange(from, to);
                        if (
                            from.Year < 1990
                            || to
                                > DateOnly.FromDateTime(
                                    TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone)
                                )
                        )
                            throw new ArgumentException("Invalid sync dates.");
                        var excluded = await c.ExecuteScalarAsync<int>(
                            "SELECT count(*) FROM excluded_days WHERE source_id=@id AND day BETWEEN @from AND @to",
                            new
                            {
                                id,
                                from,
                                to,
                            },
                            tx
                        );
                        var queued = await c.ExecuteAsync(
                            """
                            INSERT INTO sync_jobs(source_id,day)
                            SELECT @id,@from::date+n FROM generate_series(0,@to::date-@from::date) n
                            WHERE NOT EXISTS(SELECT FROM excluded_days WHERE source_id=@id AND day=@from::date+n)
                            ON CONFLICT(source_id,day) DO UPDATE SET due_at=least(sync_jobs.due_at,now())
                            WHERE sync_jobs.last_error IS NULL OR sync_jobs.due_at<=now()
                            """,
                            new
                            {
                                id,
                                from,
                                to,
                            },
                            tx
                        );
                        await tx.CommitAsync();
                        return Results.Accepted(
                            value: new
                            {
                                queued,
                                excluded,
                                deferred = to.DayNumber - from.DayNumber + 1 - excluded - queued,
                            }
                        );
                    case "sync":
                        var today = DateOnly.FromDateTime(
                            TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone)
                        );
                        var day = input.Day ?? today;
                        if (day.Year < 1990 || day > today)
                            throw new ArgumentException("Invalid sync date.");
                        if (
                            await c.ExecuteScalarAsync<bool>(
                                "SELECT EXISTS(SELECT FROM excluded_days WHERE source_id=@id AND day=@day)",
                                new { id, day },
                                tx
                            )
                        )
                            return Results.Conflict(
                                new
                                {
                                    error = "This period was erased and excluded from future imports.",
                                }
                            );
                        await c.ExecuteAsync(
                            "INSERT INTO sync_jobs(source_id,day,due_at) VALUES (@id,@day,now()) ON CONFLICT(source_id,day) DO UPDATE SET due_at=now()",
                            new { id, day },
                            tx
                        );
                        goto case "resume";
                    case "resume":
                        if (
                            UsesGarminAccount(kind)
                            && !await c.ExecuteScalarAsync<bool>(
                                "SELECT EXISTS(SELECT FROM garmin_account)",
                                transaction: tx
                            )
                        )
                            return Results.Conflict(
                                new { error = "Save the Garmin account key first." }
                            );
                        await c.ExecuteAsync(
                            "UPDATE sources SET paused=false,next_run=now(),failures=0 WHERE id=@id",
                            new { id },
                            tx
                        );
                        break;
                    default:
                        throw new ArgumentException("Unknown action.");
                }
                await tx.CommitAsync();
                return Results.Accepted();
            }
        );
        CoverageReport.Map(api);
        api.MapGet("/connections/{id:guid}/coverage", (Guid id, NpgsqlDataSource db) =>
            Database.List(
                db,
                "SELECT dataset,day,record_count AS count,received_at FROM source_windows WHERE source_id=@id ORDER BY day DESC,dataset LIMIT 120",
                new { id }
            )
        );
    }
}

static class SourceJson
{
    internal static JsonElement Child(this JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? v : default;

    internal static string? String(this JsonElement e, string key) =>
        e.Child(key).ValueKind == JsonValueKind.String ? e.Child(key).GetString() : null;

    internal static double? Number(this JsonElement e, string key) =>
        e.Child(key) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var n)
            ? n
            : null;

    internal static DateTime? Instant(this JsonElement e, string key)
    {
        var v = e.Child(key);
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var ms))
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
        return DateTimeOffset.TryParse(
            e.String(key),
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal,
            out var stamp
        )
            ? stamp.UtcDateTime
            : null;
    }
}
