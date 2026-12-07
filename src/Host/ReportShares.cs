using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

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
            if (input.Tool == PatternShare.ToolName)
                PatternShare.Validate(input.Result);
            if (input.Tool == CorrelationShare.ToolName)
                CorrelationShare.Validate(input.Result);
            if (input.Tool == PeriodComparisonShare.ToolName && !PeriodComparisonShare.IsValid(input.Result))
                return Results.BadRequest(new { error = "Share exactly one aggregate period comparison." });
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
        api.MapPost("/shares/redeem", (ShareGrant input, ReportShares store) =>
            {
                var json = store.Redeem(input.Tool, input.Grant, null);
                return json is null ? Results.NotFound() : Results.Text(json, "application/json");
            })
            .AllowAnonymous()
            .WithDescription("Redeem an approved local stdio report with its single-use grant and matching tool name.")
            .Produces<JsonElement>().Produces(404);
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

record ShareGrant(string Tool, string Grant);
