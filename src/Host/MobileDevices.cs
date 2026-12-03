using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

sealed record DeviceLabel(string Label);
sealed record PairingCode(string Code, DateTime ExpiresAt);
sealed record DeviceCode(string Code);
sealed record DeviceCredential(Guid Id, string Token);
sealed record PairedDevice(Guid Id, string Label, DateTime PairedAt);

static class MobileDevices
{
    static byte[] Hash(string value) => SHA256.HashData(Encoding.ASCII.GetBytes(value));

    public static void Map(RouteGroupBuilder owner, WebApplication app)
    {
        var management = owner.MapGroup("/mobile-devices");
        management.MapGet("", async (NpgsqlDataSource db) =>
        {
            await using var c = await db.OpenConnectionAsync();
            return (await c.QueryAsync<PairedDevice>(
                "SELECT id, label, paired_at AS PairedAt FROM mobile_devices ORDER BY paired_at, id")).ToList();
        });
        management.MapPost("/pairing", CreateCode).Produces<PairingCode>().Produces(400);
        management.MapDelete("/{id:guid}", async (Guid id, NpgsqlDataSource db) =>
        {
            await using var c = await db.OpenConnectionAsync();
            await c.ExecuteAsync("DELETE FROM mobile_devices WHERE id=@id", new { id });
            return Results.NoContent();
        }).Produces(204);

        var mobile = app.MapGroup("/api/mobile/v1");
        mobile.MapPost("/pair", Redeem).RequireRateLimiting("device-pairing");
        mobile.MapGet("/entry-types", Definitions);
        mobile.MapPost("/entries", Upload).WithMetadata(new RequestSizeLimitAttribute(65536));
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

    static async Task<bool> IsPaired(HttpContext context, NpgsqlConnection c, NpgsqlTransaction tx)
    {
        var bearer = context.Request.Headers.Authorization.ToString();
        if (bearer.Length != 71 || !bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return false;
        return await c.QuerySingleOrDefaultAsync<Guid?>(
            "SELECT id FROM mobile_devices WHERE token_hash=@hash FOR SHARE", new { hash = Hash(bearer[7..]) }, tx) != null;
    }

    static async Task<IResult> Definitions(HttpContext context, NpgsqlDataSource db)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        if (!await IsPaired(context, c, tx)) return Results.Unauthorized();
        var catalog = await c.QuerySingleAsync<string>("""
            SELECT jsonb_build_object('types',coalesce(jsonb_agg(to_jsonb(t) ORDER BY t.label,t.key),'[]'))::text
            FROM (SELECT DISTINCT ON (key) key, version, label, fields FROM entry_types ORDER BY key,version DESC) t
            """, transaction: tx);
        await tx.CommitAsync();
        return Results.Text(catalog, "application/json");
    }

    static async Task<IResult> Upload(HttpContext context, EntryInput input, NpgsqlDataSource db, Privacy privacy)
    {
        await using var c = await db.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        if (!await IsPaired(context, c, tx)) return Results.Unauthorized();
        if (input.Photo != null || input.RemovePhoto)
            throw new ArgumentException("Mobile quick entries do not support photo changes.");
        var result = await Journal.SaveInTransaction(input, c, tx, null, privacy);
        if (result is not IStatusCodeHttpResult { StatusCode: >= 400 }) await tx.CommitAsync();
        return result;
    }
}
