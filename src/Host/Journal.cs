using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Life;

record EntryInput(
    Guid Id,
    string Type,
    int TypeVersion,
    DateTimeOffset ObservedAt,
    DateTimeOffset RecordedAt,
    string Zone,
    JsonElement Values,
    MealPixels? Photo = null,
    bool RemovePhoto = false
);

static class Journal
{
    internal const string Projection = """
        id,type,type_version AS "typeVersion", observed_at AS "observedAt", recorded_at AS "recordedAt",
        ingested_at AS "ingestedAt", zone, values_json AS values,version,input_method AS "inputMethod",
        EXISTS(SELECT FROM meal_photos p WHERE p.entry_id=entries.id) AS "hasPhoto"
        """;

    public static void Map(RouteGroupBuilder api)
    {
        MealPhotos.Map(api);
        Recipes.Map(api);
        api.MapGet("/entries/summary", JournalTotals.Read).Produces<JournalTotal>().Produces(400)
            .WithDescription("Count journal event starts and optionally sum a version-compatible numeric field. The total is an exact decimal string.");
        api.MapPost("/entries/search", JournalSearch.Read).Produces<EventPage>().Produces(400)
            .WithDescription("Search event starts within inclusive local dates. Text matches type labels and string values, including ingredient names. Values are optional. A cursor resumes the same selection.");
        api.MapGet("/entry-types", (NpgsqlDataSource db) =>
            Database.List(
                db,
                """
                SELECT key,version,label,fields,key=ANY(@keys) AS "builtIn",
                       key=ANY(@dayKeys) AS "dayConfirmation"
                FROM entry_types ORDER BY key,version DESC
                """,
                new
                {
                    keys = Catalog.Builtins.Select(type => type.Key).ToArray(),
                    dayKeys = Catalog.Builtins.Select(type => type.Key).Where(Catalog.IsDayConfirmation).ToArray(),
                }
            )
        );
        api.MapPost("/entry-types", async (EntryType input, NpgsqlDataSource db) =>
        {
            Catalog.ValidateType(input);
            if (Catalog.Builtins.Any(t => t.Key == input.Key))
                return Results.Conflict(new { error = "This is a built-in type." });
            await using var c = await db.OpenConnectionAsync();
            var inserted = await c.ExecuteAsync(
                """
                INSERT INTO entry_types(key,version,label,fields)
                SELECT @key,@version,@label,CAST(@fields AS jsonb)
                WHERE @version=(SELECT COALESCE(max(version),0)+1 FROM entry_types WHERE key=@key)
                ON CONFLICT DO NOTHING
                """,
                new
                {
                    input.Key,
                    input.Version,
                    input.Label,
                    fields = JsonSerializer.Serialize(input.Fields, Database.Json),
                }
            );
            return inserted == 1
                ? Results.NoContent()
                : Results.Conflict(new { error = "Reload the current type version." });
        });
        api.MapGet(
            "/entries",
            (DateOnly day, bool? includeOngoing, NpgsqlDataSource db, TimeZoneInfo zone) =>
                Database.List(
                    db,
                    $$"""
                    SELECT {{Projection}} FROM entries WHERE NOT deleted AND (
                        (observed_at>=@start AND observed_at<@end) OR
                        (@ongoing AND observed_at<@start AND type IN ('journal.illness','journal.vacation') AND
                         CASE WHEN type IN ('journal.illness','journal.vacation') AND values_json->>'last_day' IS NOT NULL
                           THEN ((values_json->>'last_day')::date+1)::timestamp AT TIME ZONE zone > @start ELSE true END) OR
                        (@ongoing AND observed_at<@start AND type IN ('headache','mood','energy') AND
                         CASE WHEN values_json->>'end' ~ '(Z|[+-][0-9]{2}:[0-9]{2})$'
                              AND pg_input_is_valid(values_json->>'end','timestamptz')
                              THEN (values_json->>'end')::timestamptz > @start ELSE false END))
                    ORDER BY observed_at DESC,id
                    """,
                    new
                    {
                        start = Database.Midnight(day, zone),
                        end = Database.Midnight(day.AddDays(1), zone),
                        ongoing = includeOngoing ?? false,
                    }
                )
        );
        api.MapPost("/entries", (EntryInput input, NpgsqlDataSource db, Privacy privacy) =>
            Save(input, db, null, privacy)
        ).Produces<SavedEntry>().Produces(400).Produces(409).Produces(410);
        api.MapPost(
            "/entries/{id:guid}/receipt",
            async (Guid id, EntryInput original, NpgsqlDataSource db) =>
            {
                if (
                    id != original.Id
                    || original.RemovePhoto
                    || original.Values.ValueKind != JsonValueKind.Object
                )
                    throw new ArgumentException("Provide the original queued entry.");
                original = NormalizePeriodZone(original);
                var image = original.Photo == null ? null : MealPhotos.Encode(original.Photo);
                var hash = CreationHash(original, SortedValues(original), image);
                await using var connection = await db.OpenConnectionAsync();
                var version = await connection.QuerySingleOrDefaultAsync<int?>(
                    "SELECT version FROM entries WHERE id=@id AND original_hash=@hash AND version=1 AND NOT deleted",
                    new { id, hash }
                );
                return version.HasValue ? Results.Ok(new EntryReceipt(version.Value)) : Results.StatusCode(412);
            }
        ).Produces<EntryReceipt>().Produces(400).Produces(412);
        api.MapPost(
            "/ai/drafts/confirm",
            async (EntryInput[] items, string? source, NpgsqlDataSource db, Privacy privacy) =>
            {
                if (
                    items.Length is < 1 or > 24
                    || items.Select(e => e.Id).Distinct().Count() != items.Length
                )
                    throw new ArgumentException("Select 1 to 24 separate drafts.");
                if (items.Any(item => Catalog.IsDayConfirmation(item.Type)))
                    throw new ArgumentException("Record day confirmations directly in the journal.");
                if (
                    source != null
                    && (source != "photo" || items.Length != 1 || items[0].Type != "meal")
                )
                    throw new ArgumentException("Confirm one meal for a photo draft.");
                await using var c = await db.OpenConnectionAsync();
                await using var tx = await c.BeginTransactionAsync();
                foreach (var item in items.OrderBy(i => i.Id))
                {
                    var result = await SaveInTransaction(
                        item,
                        c,
                        tx,
                        null,
                        privacy,
                        source == "photo" ? "photo-ai-confirmed" : "ai-confirmed"
                    );
                    if (result is IStatusCodeHttpResult { StatusCode: >= 400 })
                        return result;
                }
                await tx.CommitAsync();
                return Results.Ok(new { count = items.Length });
            }
        );
        api.MapPatch(
            "/entries/{id:guid}",
            (
                Guid id,
                EntryInput input,
                HttpRequest request,
                NpgsqlDataSource db,
                Privacy privacy
            ) =>
            {
                if (id != input.Id)
                    throw new ArgumentException("Invalid entry ID.");
                if (!int.TryParse(request.Headers.IfMatch.ToString().Trim('"'), out var expected))
                    return Task.FromResult(Results.StatusCode(428));
                return Save(input, db, expected, privacy);
            }
        ).WithMatchHeader("Quoted version of the entry being corrected.")
            .Produces<SavedEntry>().Produces(400).Produces(410).Produces(412).Produces(428);
        api.MapDelete(
            "/entries/{id:guid}",
            async (Guid id, HttpRequest request, NpgsqlDataSource db, Privacy privacy) =>
            {
                if (!int.TryParse(request.Headers.IfMatch.ToString().Trim('"'), out var version))
                    return Results.StatusCode(428);
                await using var c = await db.OpenConnectionAsync();
                await using var tx = await c.BeginTransactionAsync();
                await c.ExecuteAsync(
                    "SELECT pg_advisory_xact_lock(hashtextextended(CAST(@id AS text),2))",
                    new { id },
                    tx
                );
                var found = await c.QuerySingleOrDefaultAsync<Guid?>(
                    "SELECT id FROM entries WHERE id=@id AND version=@version FOR UPDATE",
                    new { id, version },
                    tx
                );
                if (found == null)
                    return Results.StatusCode(412);
                var erasure = new Erasure(id, null);
                await privacy.Record(erasure);
                await Privacy.Apply(c, tx, erasure);
                await tx.CommitAsync();
                return Results.NoContent();
            }
        ).WithMatchHeader("Quoted version of the entry being erased.").Produces(204).Produces(412).Produces(428);
        api.MapGet("/export", Export);
    }

    static async Task<IResult> Save(
        EntryInput input,
        NpgsqlDataSource db,
        int? expected,
        Privacy privacy
    )
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        var result = await SaveInTransaction(input, c, tx, expected, privacy);
        if (result is not IStatusCodeHttpResult { StatusCode: >= 400 })
            await tx.CommitAsync();
        return result;
    }

    internal static async Task<IResult> SaveInTransaction(
        EntryInput input,
        NpgsqlConnection c,
        NpgsqlTransaction tx,
        int? expected,
        Privacy privacy,
        string method = "manual"
    )
    {
        if (
            (input.Photo != null || input.RemovePhoto) && input.Type != "meal"
            || input.RemovePhoto && (input.Photo != null || expected == null)
        )
            throw new ArgumentException("Choose a single photo operation for a meal.");
        var image = input.Photo == null ? null : MealPhotos.Encode(input.Photo);
        if (
            input.Id == Guid.Empty
            || input.RecordedAt.Year < 1900
            || input.ObservedAt.Year < 1900
            || input.Zone is null
            || !TimeZoneInfo.TryFindSystemTimeZoneById(input.Zone, out var entryZone)
        )
            throw new ArgumentException("Check the date and time zone.");
        input = NormalizePeriodZone(input);
        await LockEntry(c, tx, input.Id);
        if (
            await c.ExecuteScalarAsync<bool>(
                "SELECT EXISTS(SELECT FROM erased_entries WHERE id=@id)",
                new { input.Id },
                tx
            )
        )
            return Results.StatusCode(410);
        var schema = await c.QuerySingleOrDefaultAsync<string>(
            "SELECT fields::text FROM entry_types WHERE key=@type AND version=@typeVersion",
            input,
            tx
        );
        if (schema == null)
            throw new ArgumentException("Unknown type version.");
        Catalog.ValidateValues(
            JsonSerializer.Deserialize<Field[]>(schema, Database.Json)!,
            input.Values
        );
        if (input.TypeVersion == 2 && input.Type is ("energy" or "mood")
            && input.Values.String("end") is string finish)
        {
            if (!DateTime.TryParse(finish, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var end)
                || end.Kind == DateTimeKind.Unspecified || end.ToUniversalTime() <= input.ObservedAt.UtcDateTime)
                throw new ArgumentException("Choose an end with a UTC offset after the start.");
        }
        if (
            input.Type is "journal.illness" or "journal.vacation"
            && input.Values.String("last_day") is string lastDay
        )
        {
            var startDay = DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(input.ObservedAt, entryZone).DateTime
            );
            if (DateOnly.ParseExact(lastDay, "yyyy-MM-dd") < startDay)
                throw new ArgumentException(
                    "The last day must be on or after the local start day."
                );
        }
        var values = SortedValues(input);
        var args = new
        {
            input.Id,
            input.Type,
            input.TypeVersion,
            observed = input.ObservedAt.UtcDateTime,
            recorded = input.RecordedAt.UtcDateTime,
            input.Zone,
            values,
            hash = CreationHash(input, values, image),
            expected,
            method,
        };
        if (expected == null)
        {
            var count = await c.ExecuteAsync(
                """
                INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash,input_method)
                VALUES(@id,@type,@typeVersion,@observed,@recorded,@zone,CAST(@values AS jsonb),@hash,@method) ON CONFLICT DO NOTHING
                """,
                args,
                tx
            );
            if (count == 0)
            {
                var old = await c.QuerySingleAsync<(string Hash, bool Deleted)>(
                    "SELECT original_hash,deleted FROM entries WHERE id=@id",
                    args,
                    tx
                );
                if (old.Deleted)
                    return Results.StatusCode(410);
                if (old.Hash != args.hash)
                    return Results.Conflict(
                        new { error = "Another entry already uses this ID with different content." }
                    );
                return Results.Ok(new SavedEntry(input.Id));
            }
        }
        else
        {
            var changed = await c.ExecuteAsync(
                """
                INSERT INTO entry_revisions(entry_id,version,observed_at,values_json)
                SELECT id,version,observed_at,values_json FROM entries WHERE id=@id AND NOT deleted
                AND version=@expected AND type=@type AND type_version=@typeVersion FOR UPDATE
                """,
                args,
                tx
            );
            if (changed == 0)
                return Results.StatusCode(412);
            await c.ExecuteAsync(
                "UPDATE entries SET observed_at=@observed,zone=@zone,values_json=CAST(@values AS jsonb),version=version+1 WHERE id=@id",
                args,
                tx
            );
        }
        if (image != null || input.RemovePhoto)
            await MealPhotos.Change(c, tx, input.Id, image, privacy);
        return Results.Ok(new SavedEntry(input.Id));
    }

    internal static Task LockEntry(NpgsqlConnection c, NpgsqlTransaction tx, Guid id) =>
        c.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@id AS text),2))", new { id }, tx);

    internal static string MobileFingerprint(EntryInput input)
    {
        if (input.Photo != null || input.RemovePhoto || input.Values.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Provide a journal entry with structured values and no photo.");
        input = NormalizePeriodZone(input);
        return CreationHash(input, SortedValues(input), null);
    }

    static EntryInput NormalizePeriodZone(EntryInput input) =>
        input.Type is "journal.illness" or "journal.vacation"
        && input.Zone != null
        && TimeZoneInfo.TryConvertWindowsIdToIanaId(input.Zone, out var ianaZone)
            ? input with
            {
                Zone = ianaZone,
            }
            : input;

    static string SortedValues(EntryInput input) =>
        JsonSerializer.Serialize(
            input
                .Values.EnumerateObject()
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .ToDictionary(p => p.Name, p => p.Value)
        );

    static string CreationHash(EntryInput input, string values, byte[]? image)
    {
        var payload = JsonSerializer.Serialize(
            new
            {
                input.Type,
                input.TypeVersion,
                when = input.ObservedAt.UtcDateTime,
                recorded = input.RecordedAt.UtcDateTime,
                input.Zone,
                values,
            }
        );
        if (image != null)
            payload += "\n" + Convert.ToHexString(SHA256.HashData(image));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    static async Task<IResult> Export(NpgsqlDataSource db)
    {
        await using var c = await db.OpenConnectionAsync();
        var json = await c.QuerySingleAsync<string>(
            """
            SELECT jsonb_build_object('format','life-export-1','exportedAt',now(),
              'types',(SELECT coalesce(jsonb_agg(t),'[]') FROM entry_types t),
              'entries',(SELECT coalesce(jsonb_agg(to_jsonb(e)-'original_hash'-'deleted'),'[]') FROM entries e WHERE NOT deleted),
              'sources',(SELECT coalesce(jsonb_agg(jsonb_build_object('id',id,'kind',kind,'label',label,'entity',entity)),'[]') FROM sources),
              'points',(SELECT coalesce(jsonb_agg(p),'[]') FROM points p),
              'nights',(SELECT coalesce(jsonb_agg(n),'[]') FROM nights n),
              'nightCorrections',(SELECT coalesce(jsonb_agg(c ORDER BY source_id,day,revision),'[]') FROM night_corrections c),
                'experiments',(SELECT coalesce(jsonb_agg(x),'[]') FROM analysis_experiments x),
                'experimentProtocols',(SELECT coalesce(jsonb_agg(x),'[]') FROM experiment_protocols x),
                'experimentDays',(SELECT coalesce(jsonb_agg(x),'[]') FROM experiment_days x))::text
            """
        );
        return Results.File(Encoding.UTF8.GetBytes(json), "application/json", "life-export.json");
    }
}
