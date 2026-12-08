using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;

namespace Life;

// A read-only agent receives exactly one owner-reviewed result. Restarting revokes all grants.
sealed class ReportShares
{
    internal static readonly IReadOnlyDictionary<string, string> Tools = LoadTools();
    internal static readonly JsonSerializerOptions StrictPreviewJson = new(Database.Json)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
    };

    static Dictionary<string, string> LoadTools()
    {
        using var resource = typeof(ReportShares).Assembly.GetManifestResourceStream("Life.McpTools")
            ?? throw new InvalidOperationException("The MCP tool catalog is missing.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(resource)
            ?? throw new InvalidDataException("The MCP tool catalog is empty.");
    }
    readonly Dictionary<
        string,
        (string Tool, string? Client, string Json, DateTimeOffset Expires)
    > grants = [];
    readonly object gate = new();

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/shares", (ShareInput input, ReportShares store, McpAccess access) =>
        {
            if (
                input.Tool == null || !Tools.ContainsKey(input.Tool)
                || input.Result.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object)
            )
                throw new ArgumentException("Unknown report.");
            if (input.Client is not null && !access.Clients.Contains(input.Client))
                throw new ArgumentException("Choose a configured MCP client.");
            var json = input.Result.GetRawText();
            if (json.Length > 100_000)
                throw new ArgumentException("Select a smaller range or fewer records.");
            if (!ReportSharePolicy.IsValid(input.Tool, input.Result))
                return Results.BadRequest(new { error = "Share one reviewed report matching the selected tool." });
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var expires = DateTimeOffset.UtcNow.AddMinutes(10);
            lock (store.gate)
            {
                foreach (
                    var expired in store
                        .grants.Where(p => p.Value.Expires <= DateTimeOffset.UtcNow)
                        .Select(p => p.Key)
                        .ToArray()
                )
                    store.grants.Remove(expired);
                if (store.grants.Count >= 24)
                    return Results.StatusCode(429);
                store.grants[key] = (input.Tool, input.Client, json, expires);
            }
            return Results.Ok(new { grant = key, expires });
        });
        api.MapPost("/shares/revoke", (ReportShares store) =>
        {
            lock (store.gate)
                store.grants.Clear();
            return Results.NoContent();
        });
        api.MapPost("/shares/redeem", async (ShareGrant input, ReportShares store, HttpContext ctx) =>
            {
                if (McpRawData.IsTool(input.Tool))
                {
                    if (!await McpRawCredentials.IsAuthorized(ctx.Request,
                        ctx.RequestServices.GetRequiredService<NpgsqlDataSource>(), ctx.RequestAborted))
                        return Results.Unauthorized();
                    if (input.Grant != null || input.Arguments is not { ValueKind: JsonValueKind.Object } arguments)
                        return Results.BadRequest(new { error = "Provide raw-data tool arguments." });
                    return Results.Ok(await ctx.RequestServices.GetRequiredService<McpRawData>()
                        .Execute(input.Tool, arguments, ctx.RequestAborted));
                }
                if (input.Arguments != null) return Results.BadRequest(new { error = "Provide a report grant." });
                var json = store.Redeem(input.Tool, input.Grant, null);
                return json is null ? Results.NotFound() : Results.Text(json, "application/json");
            })
            .AllowAnonymous()
            .WithDescription("Redeem an approved stdio report or read raw data using a dedicated bearer credential.")
            .Produces<JsonElement>().Produces(400).Produces(401).Produces(404);
    }

    internal string? Redeem(string tool, string? grant, string? client)
    {
        lock (gate)
        {
            if (
                grant is not { Length: 64 }
                || !grants.TryGetValue(grant, out var share)
                || share.Tool != tool
                || share.Client != client
                || share.Expires <= DateTimeOffset.UtcNow
            )
                return null;
            grants.Remove(grant);
            return share.Json;
        }
    }
}

record ShareInput(string Tool, JsonElement Result, string? Client = null);

record ShareGrant(string Tool, string? Grant = null, JsonElement? Arguments = null);
