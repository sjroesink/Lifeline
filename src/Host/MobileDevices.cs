using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

sealed record DeviceLabel(string Label);
sealed record PairingCode(string Code, DateTime ExpiresAt);
sealed record DeviceCode(string Code);
sealed record DeviceCredential(Guid Id, string Token);
sealed record PairedDevice(Guid Id, string Label, DateTime PairedAt, bool LocationHistoryAccess, bool LocationNameEdit,
    bool LocationCorrectionEdit, bool LocationManualEdit, bool GoogleTimelineImport, bool GoogleTimelineErase, bool LocationManualTripEdit);
sealed record MobileDeviceAccess(Guid Id, bool LocationHistoryAccess, bool LocationNameEdit,
    bool LocationCorrectionEdit, bool LocationManualEdit, bool GoogleTimelineImport, bool GoogleTimelineErase, bool LocationManualTripEdit);
sealed record LocationHistoryAccess([property: JsonRequired] bool Enabled);
sealed record MobileCorrection(EntryInput Original, int ExpectedVersion, DateTimeOffset ObservedAt, JsonElement Values);
sealed record MobileErasure(EntryInput Original, int ExpectedVersion);

static class MobileDevices
{
    static byte[] Hash(string value) => SHA256.HashData(Encoding.ASCII.GetBytes(value));

    internal static Guid InstallationId(string key)
    {
        if (key is not { Length: 64 } || !key.All(Uri.IsHexDigit))
            throw new ArgumentException("Provide a valid installation key.");
        return new Guid(SHA256.HashData(Convert.FromHexString(key)).AsSpan(0, 16));
    }

    public static void Map(RouteGroupBuilder owner, WebApplication app)
    {
        var management = owner.MapGroup("/mobile-devices");
        management.MapGet("", async (NpgsqlDataSource db) =>
        {
            await using var c = await db.OpenConnectionAsync();
            return (await c.QueryAsync<PairedDevice>(
                """
                SELECT id,label,paired_at AS PairedAt,location_history_access AS LocationHistoryAccess,
                    location_name_edit AS LocationNameEdit,location_correction_edit AS LocationCorrectionEdit,
                    location_manual_edit AS LocationManualEdit,google_timeline_import AS GoogleTimelineImport,
                    google_timeline_erase AS GoogleTimelineErase,location_manual_trip_edit AS LocationManualTripEdit
                FROM mobile_devices ORDER BY paired_at,id
                """)).ToList();
        });
        management.MapPost("/pairing", CreateCode).Produces<PairingCode>().Produces(400);
        management.MapPut("/{id:guid}/location-history", SetLocationAccess).Produces(204).Produces(404);
        management.MapPut("/{id:guid}/location-name-edit", SetLocationNameEdit).Produces(204).Produces(409);
        management.MapPut("/{id:guid}/location-correction-edit", SetLocationCorrectionEdit).Produces(204).Produces(409);
        management.MapPut("/{id:guid}/location-manual-edit", SetLocationManualEdit).Produces(204).Produces(409);
        management.MapPut("/{id:guid}/location-manual-trip-edit", SetLocationManualTripEdit).Produces(204).Produces(409);
        management.MapPut("/{id:guid}/google-timeline-import", SetGoogleImport).Produces(204).Produces(409);
        management.MapPut("/{id:guid}/google-timeline-erase", SetGoogleErasure).Produces(204).Produces(409);
        management.MapDelete("/{id:guid}", async (Guid id, NpgsqlDataSource db) =>
        {
            await using var c = await db.OpenConnectionAsync();
            await c.ExecuteAsync("DELETE FROM mobile_devices WHERE id=@id", new { id });
            return Results.NoContent();
        }).Produces(204);

        var mobile = app.MapGroup("/api/mobile/v1");
        RouteTracks.Map(owner, mobile);
        LocationTimeline.MapMobile(mobile);
        GoogleTimelineImport.MapMobile(mobile);
        AndroidMapRegion.Map(mobile);
        ScreenTime.Map(owner, mobile);
        mobile.MapPost("/pair", Redeem).RequireRateLimiting("device-pairing");
        mobile.MapGet("/entry-types", Definitions);
        mobile.MapPost("/entries", Upload).WithMetadata(new RequestSizeLimitAttribute(65536));
        mobile.MapPost("/entries/correct", Correct).WithMetadata(new RequestSizeLimitAttribute(135168));
        mobile.MapPost("/entries/erase", Erase).WithMetadata(new RequestSizeLimitAttribute(65536));
    }

    static async Task<IResult> SetLocationAccess(Guid id, LocationHistoryAccess input, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        var changed = await c.ExecuteAsync(new CommandDefinition(
            """
            UPDATE mobile_devices SET location_history_access=@enabled,location_name_edit=@enabled AND location_name_edit,
                location_correction_edit=@enabled AND location_correction_edit,
                location_manual_edit=@enabled AND location_manual_edit,
                location_manual_trip_edit=@enabled AND location_manual_trip_edit,
                google_timeline_import=@enabled AND google_timeline_import,google_timeline_erase=@enabled AND google_timeline_erase WHERE id=@id
            """,
            new { id, enabled = input.Enabled }, cancellationToken: ct));
        return changed == 1 ? Results.NoContent() : Results.NotFound();
    }

    static async Task<IResult> SetLocationCorrectionEdit(Guid id, LocationHistoryAccess input, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        var changed = await c.ExecuteAsync(new CommandDefinition("""
            UPDATE mobile_devices SET location_correction_edit=@enabled WHERE id=@id AND (NOT @enabled OR location_history_access)
            """, new { id, enabled = input.Enabled }, cancellationToken: ct));
        return changed == 1 ? Results.NoContent() : Results.Conflict();
    }

    static async Task<IResult> SetLocationNameEdit(Guid id, LocationHistoryAccess input, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        var changed = await c.ExecuteAsync(new CommandDefinition("""
            UPDATE mobile_devices SET location_name_edit=@enabled WHERE id=@id AND (NOT @enabled OR location_history_access)
            """, new { id, enabled = input.Enabled }, cancellationToken: ct));
        return changed == 1 ? Results.NoContent() : Results.Conflict();
    }

    static async Task<IResult> SetLocationManualEdit(Guid id, LocationHistoryAccess input, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        var changed = await c.ExecuteAsync(new CommandDefinition("""
            UPDATE mobile_devices SET location_manual_edit=@enabled WHERE id=@id AND (NOT @enabled OR location_history_access)
            """, new { id, enabled = input.Enabled }, cancellationToken: ct));
        return changed == 1 ? Results.NoContent() : Results.Conflict();
    }

    static async Task<IResult> SetGoogleImport(Guid id, LocationHistoryAccess input, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        var changed = await c.ExecuteAsync(new CommandDefinition("""
            UPDATE mobile_devices SET google_timeline_import=@enabled WHERE id=@id AND (NOT @enabled OR location_history_access)
            """, new { id, enabled = input.Enabled }, cancellationToken: ct));
        return changed == 1 ? Results.NoContent() : Results.Conflict();
    }

    static async Task<IResult> SetLocationManualTripEdit(Guid id, LocationHistoryAccess input, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        var changed = await c.ExecuteAsync(new CommandDefinition("""
            UPDATE mobile_devices SET location_manual_trip_edit=@enabled WHERE id=@id AND (NOT @enabled OR location_history_access)
            """, new { id, enabled = input.Enabled }, cancellationToken: ct));
        return changed == 1 ? Results.NoContent() : Results.Conflict();
    }

    static async Task<IResult> SetGoogleErasure(Guid id, LocationHistoryAccess input, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        var changed = await c.ExecuteAsync(new CommandDefinition("""
            UPDATE mobile_devices SET google_timeline_erase=@enabled WHERE id=@id AND (NOT @enabled OR location_history_access)
            """, new { id, enabled = input.Enabled }, cancellationToken: ct));
        return changed == 1 ? Results.NoContent() : Results.Conflict();
    }

    static async Task<IResult> CreateCode(DeviceLabel input, NpgsqlDataSource db)
    {
        var label = input.Label?.Trim();
        if (string.IsNullOrEmpty(label) || label.Length > 80)
            throw new ArgumentException("Provide a device name of up to 80 characters.");
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
        await using var c = await db.OpenConnectionAsync();
        var expires = await c.QuerySingleAsync<DateTime>("""
            INSERT INTO mobile_pairing VALUES (true,@label,@hash,now()+interval '10 minutes')
            ON CONFLICT (singleton) DO UPDATE SET label=excluded.label, code_hash=excluded.code_hash,
                expires_at=excluded.expires_at RETURNING expires_at
            """, new { label, hash = Hash(code) });
        return Results.Ok(new PairingCode(code, expires));
    }

    static async Task<IResult> Redeem(DeviceCode input, NpgsqlDataSource db)
    {
        var code = input.Code?.Trim().ToUpperInvariant();
        if (code is not { Length: 12 } || !code.All(Uri.IsHexDigit)) return Results.Unauthorized();
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        var label = await c.QuerySingleOrDefaultAsync<string>("""
            DELETE FROM mobile_pairing WHERE code_hash=@hash AND expires_at>clock_timestamp() RETURNING label
            """, new { hash = Hash(code) }, tx);
        if (label == null) return Results.Unauthorized();
        var id = Guid.NewGuid();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await c.ExecuteAsync("INSERT INTO mobile_devices(id,label,token_hash) VALUES (@id,@label,@hash)",
            new { id, label, hash = Hash(token) }, tx);
        await tx.CommitAsync();
        return Results.Ok(new DeviceCredential(id, token));
    }

    internal static async Task<Guid?> PairedId(HttpContext context, NpgsqlConnection c, NpgsqlTransaction tx) =>
        (await Access(context, c, tx))?.Id;

    internal static async Task<MobileDeviceAccess?> Access(HttpContext context, NpgsqlConnection c, NpgsqlTransaction tx)
    {
        var bearer = context.Request.Headers.Authorization.ToString();
        if (bearer.Length != 71 || !bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return null;
        return await c.QuerySingleOrDefaultAsync<MobileDeviceAccess>(
            """
            SELECT id,location_history_access AS LocationHistoryAccess,location_name_edit AS LocationNameEdit,
                location_correction_edit AS LocationCorrectionEdit,location_manual_edit AS LocationManualEdit,
                google_timeline_import AS GoogleTimelineImport,google_timeline_erase AS GoogleTimelineErase,
                location_manual_trip_edit AS LocationManualTripEdit
            FROM mobile_devices WHERE token_hash=@hash FOR SHARE
            """,
            new { hash = Hash(bearer[7..]) }, tx);
    }

    static async Task<IResult> Definitions(HttpContext context, NpgsqlDataSource db, TimeZoneInfo zone)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        if (await PairedId(context, c, tx) == null) return Results.Unauthorized();
        var catalog = await c.QuerySingleAsync<string>("""
            SELECT jsonb_build_object('zone',@zone,'types',coalesce(jsonb_agg(to_jsonb(t) ORDER BY t.label,t.key),'[]'))::text
            FROM (SELECT DISTINCT ON (key) key, version, label, fields, key=ANY(@dayKeys) AS "dayConfirmation"
                FROM entry_types ORDER BY key,version DESC) t
            """, new { zone = zone.Id, dayKeys = Catalog.Builtins.Select(type => type.Key).Where(Catalog.IsDayConfirmation).ToArray() }, tx);
        await tx.CommitAsync();
        return Results.Text(catalog, "application/json");
    }

    static async Task<IResult> Upload(HttpContext context, EntryInput input, NpgsqlDataSource db, Privacy privacy)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        if (await PairedId(context, c, tx) == null) return Results.Unauthorized();
        if (input.Photo != null || input.RemovePhoto)
            throw new ArgumentException("Mobile quick entries do not support photo changes.");
        var result = await Journal.SaveInTransaction(input, c, tx, null, privacy);
        if (result is not IStatusCodeHttpResult { StatusCode: >= 400 }) await tx.CommitAsync();
        return result;
    }

    static async Task<IResult> Correct(HttpContext context, MobileCorrection edit, NpgsqlDataSource db, Privacy privacy)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        if (await PairedId(context, c, tx) == null) return Results.Unauthorized();
        if (edit.Original == null || edit.ExpectedVersion < 1)
            throw new ArgumentException("Provide the original entry and its last confirmed version.");
        var id = edit.Original.Id;
        var originalHash = Journal.MobileFingerprint(edit.Original);
        var replacement = edit.Original with { ObservedAt = edit.ObservedAt, Values = edit.Values };
        var correctionHash = Journal.MobileFingerprint(replacement);
        await Journal.LockEntry(c, tx, id);
        if (await c.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT FROM erased_entries WHERE id=@id)", new { id }, tx))
            return Results.StatusCode(410);
        var version = await c.QuerySingleOrDefaultAsync<int?>(
            "SELECT version FROM entries WHERE id=@id AND original_hash=@originalHash AND NOT deleted",
            new { id, originalHash }, tx);
        if (version == null) return Results.Conflict();
        var expected = edit.ExpectedVersion;
        if (version == expected)
        {
            var result = await Journal.SaveInTransaction(replacement, c, tx, expected, privacy);
            if (result is IStatusCodeHttpResult { StatusCode: >= 400 }) return result;
            await c.ExecuteAsync("""
                UPDATE entry_revisions SET mobile_correction_hash=@correctionHash WHERE entry_id=@id AND version=@expected
                """, new { id, expected, correctionHash }, tx);
        }
        else if (version - 1 != expected || !await c.ExecuteScalarAsync<bool>("""
            SELECT EXISTS(SELECT FROM entry_revisions WHERE entry_id=@id AND version=@expected AND mobile_correction_hash=@correctionHash)
            """, new { id, expected, correctionHash }, tx))
            return Results.StatusCode(412);
        await tx.CommitAsync();
        return Results.Ok(new { id, version = expected + 1 });
    }

    static async Task<IResult> Erase(HttpContext context, MobileErasure input, NpgsqlDataSource db, Privacy privacy)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        if (await PairedId(context, c, tx) == null) return Results.Unauthorized();
        if (input.Original == null || input.ExpectedVersion < 1)
            throw new ArgumentException("Provide the original entry and its last confirmed version.");
        var id = input.Original.Id;
        var originalHash = Journal.MobileFingerprint(input.Original);
        await Journal.LockEntry(c, tx, id);
        if (await c.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT FROM erased_entries WHERE id=@id)", new { id }, tx))
        {
            await tx.CommitAsync();
            return Results.Ok(new { id });
        }
        var version = await c.QuerySingleOrDefaultAsync<int?>(
            "SELECT version FROM entries WHERE id=@id AND original_hash=@originalHash AND NOT deleted",
            new { id, originalHash }, tx);
        if (version == null) return Results.Conflict();
        if (version != input.ExpectedVersion) return Results.StatusCode(412);
        var erasure = new Erasure(id, null);
        await privacy.Record(erasure);
        await Privacy.Apply(c, tx, erasure);
        await tx.CommitAsync();
        return Results.Ok(new { id });
    }
}
