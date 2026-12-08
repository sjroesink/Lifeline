using System.Security.Cryptography;
using Dapper;
using Npgsql;

namespace Life;

record McpRawCredential(Guid Id, string Label, DateTime CreatedAt, DateTime ExpiresAt);
record McpRawCredentialInput(string Label, int Days);
record McpRawCredentialSecret(string Token, DateTime ExpiresAt);

static class McpRawCredentials
{
    internal static void Map(RouteGroupBuilder api)
    {
        var credentials = api.MapGroup("/mcp/raw-credentials");
        credentials.MapGet("", async (NpgsqlDataSource db, CancellationToken ct) =>
        {
            await using var connection = await db.OpenConnectionAsync(ct);
            return (await connection.QueryAsync<McpRawCredential>(new CommandDefinition("""
                SELECT id,label,created_at AS CreatedAt,expires_at AS ExpiresAt
                FROM mcp_raw_credentials WHERE expires_at>clock_timestamp() ORDER BY created_at,id
                """, cancellationToken: ct))).ToArray();
        });
        credentials.MapPost("", async (McpRawCredentialInput input, NpgsqlDataSource db, CancellationToken ct) =>
        {
            var label = input.Label?.Trim();
            if (string.IsNullOrEmpty(label) || label.Length > 80 || input.Days is < 1 or > 365)
                throw new ArgumentException("Supply a client name and a lifetime of 1 to 365 days.");
            var key = RandomNumberGenerator.GetBytes(32);
            await using var connection = await db.OpenConnectionAsync(ct);
            var expires = await connection.QuerySingleAsync<DateTime>(new CommandDefinition("""
                INSERT INTO mcp_raw_credentials(id,label,token_hash,expires_at)
                VALUES(@id,@label,@hash,now()+make_interval(days=>@days)) RETURNING expires_at
                """, new { id = Guid.NewGuid(), label, hash = SHA256.HashData(key), days = input.Days }, cancellationToken: ct));
            return TypedResults.Ok(new McpRawCredentialSecret(Convert.ToHexString(key), expires));
        }).Produces(400);
        credentials.MapDelete("/{id:guid}", async (Guid id, NpgsqlDataSource db, CancellationToken ct) =>
        {
            await using var connection = await db.OpenConnectionAsync(ct);
            await connection.ExecuteAsync(new CommandDefinition("DELETE FROM mcp_raw_credentials WHERE id=@id",
                new { id }, cancellationToken: ct));
            return Results.NoContent();
        }).Produces(204);
    }

    internal static async Task<bool> IsAuthorized(HttpRequest request, NpgsqlDataSource db, CancellationToken ct)
    {
        var bearer = request.Headers.Authorization.ToString();
        if (bearer.Length != 71 || !bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            || !bearer.AsSpan(7).ToArray().All(Uri.IsHexDigit))
            return false;
        var hash = SHA256.HashData(Convert.FromHexString(bearer.AsSpan(7)));
        await using var connection = await db.OpenConnectionAsync(ct);
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT FROM mcp_raw_credentials WHERE token_hash=@hash AND expires_at>clock_timestamp())
            """, new { hash }, cancellationToken: ct));
    }
}
