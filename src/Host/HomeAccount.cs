using System.Net.Http.Headers;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace Life;

sealed record HomeAccountStatus(bool Available, bool Configured);
sealed record HomeCredentialInput(string? Token);
sealed record HomeEntityChoice(string Id, string? Unit);

static class HomeAccount
{
    // Older sources keep their separately protected credential. Shared credentials are bound to their server URL.
    internal const string EffectiveSecret = "coalesce(nullif(s.secret,''),(SELECT secret FROM home_account WHERE base_url=s.base_url),'')";

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/home-assistant/account", Status);
        api.MapPut("/home-assistant/account", Save).Produces(204).Produces(400);
        api.MapPost("/connections/discover", Discover).Produces<HomeEntityChoice[]>().Produces(400);
    }

    static async Task<HomeAccountStatus> Status(IConfiguration config, NpgsqlDataSource db, CancellationToken ct)
    {
        var url = Sources.ConfiguredHomeUrl(config);
        if (url == null) return new(false, false);
        await using var connection = await db.OpenConnectionAsync(ct);
        return new(true, await Configured(url, connection, null, ct));
    }

    internal static Task<bool> Configured(string url, NpgsqlConnection connection, NpgsqlTransaction? tx = null,
        CancellationToken ct = default) => connection.ExecuteScalarAsync<bool>(new CommandDefinition(
        "SELECT EXISTS(SELECT FROM home_account WHERE base_url=@url)", new { url }, tx, cancellationToken: ct));

    static async Task<IResult> Save(HomeCredentialInput input, IConfiguration config, NpgsqlDataSource db,
        IDataProtectionProvider keys, IHttpClientFactory clients, CancellationToken ct)
    {
        var url = Sources.HomeUrl(config);
        var token = CheckedToken(input.Token);
        var validation = await Read(clients, url + "/api/", token, ct, data =>
            data.String("message") == "API running." ? Results.NoContent()
                : Results.BadRequest(new { error = "The configured server did not return Home Assistant status." }));
        if (validation is not Microsoft.AspNetCore.Http.HttpResults.NoContent) return validation;

        var secret = Sources.ProtectKey(keys, token);
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        // Synchronization and live writes lock their source rows before using the protected credential.
        await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT id FROM sources WHERE kind='ha' AND secret='' AND base_url=@url ORDER BY id FOR UPDATE
            """, new { url }, tx, cancellationToken: ct));
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO home_account(base_url,secret) VALUES(@url,@secret)
            ON CONFLICT(singleton) DO UPDATE SET base_url=EXCLUDED.base_url,secret=EXCLUDED.secret
            """, new { url, secret }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static async Task<string> Token(string? supplied, string url, NpgsqlDataSource db,
        IDataProtectionProvider keys, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(supplied)) return CheckedToken(supplied);
        await using var connection = await db.OpenConnectionAsync(ct);
        var secret = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT secret FROM home_account WHERE base_url=@url", new { url }, cancellationToken: ct));
        if (secret == null) throw new ArgumentException("Save the Home Assistant access token first.");
        try { return keys.CreateProtector("source-credentials").Unprotect(secret); }
        catch (System.Security.Cryptography.CryptographicException)
        { throw new ArgumentException("The Home Assistant token cannot be unlocked. Save it again."); }
    }

    static string CheckedToken(string? input)
    {
        var token = input?.Trim();
        if (string.IsNullOrEmpty(token) || token.Length > 8192 || token.Any(char.IsWhiteSpace) || token.Any(char.IsControl))
            throw new ArgumentException("Enter a valid Home Assistant access token.");
        return token;
    }

    static async Task<IResult> Discover(HomeCredentialInput input, IConfiguration config, NpgsqlDataSource db,
        IDataProtectionProvider keys, IHttpClientFactory clients, CancellationToken ct)
    {
        var url = Sources.HomeUrl(config);
        var token = await Token(input.Token, url, db, keys, ct);
        return await Read(clients, url + "/api/states", token, ct, data => data.ValueKind != JsonValueKind.Array
            ? Results.BadRequest(new { error = "Home Assistant did not return an entity list." })
            : Results.Ok(data.EnumerateArray().Where(item => item.String("entity_id") is { Length: > 0 and <= 255 })
                .Select(item => new HomeEntityChoice(item.String("entity_id")!, item.Child("attributes").String("unit_of_measurement")))
                .DistinctBy(item => item.Id).OrderBy(item => item.Id, StringComparer.Ordinal).ToArray()));
    }

    internal static async Task<IResult> Read(IHttpClientFactory clients, string url, string token, CancellationToken ct,
        Func<JsonElement, IResult> result)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var client = clients.CreateClient("sources");
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return HomeFields.UpstreamFailure(response.StatusCode);
            return result(await response.Content.ReadFromJsonAsync<JsonElement>(ct));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Results.BadRequest(new { error = "Home Assistant could not complete the request." });
        }
    }
}
