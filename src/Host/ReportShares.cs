using System.Security.Cryptography;
using System.Text.Json;

namespace Life;

// A read-only agent receives exactly one owner-reviewed result. Restarting revokes all grants.
sealed class ReportShares
{
    static readonly HashSet<string> Tools =
    [
        "list_metrics",
        "get_coverage",
        "get_series",
        "search_events",
        "compare_periods",
        "compute_correlation",
        "detect_anomalies",
        "analyze_experiment",
        "summarize_period",
    ];
    readonly Dictionary<string, (string Tool, string Json, DateTimeOffset Expires)> grants = [];
    readonly object gate = new();

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/shares", (ShareInput input, ReportShares store) =>
        {
            if (
                !Tools.Contains(input.Tool)
                || input.Result.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object)
            )
                throw new ArgumentException("Unknown report.");
            var json = input.Result.GetRawText();
            if (json.Length > 100_000)
                throw new ArgumentException("Select a smaller range or fewer records.");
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
                store.grants[key] = (input.Tool, json, expires);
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
                lock (store.gate)
                {
                    if (
                        string.IsNullOrEmpty(input.Grant)
                        || !store.grants.TryGetValue(input.Grant, out var share)
                        || share.Tool != input.Tool
                        || share.Expires <= DateTimeOffset.UtcNow
                    )
                        return Results.NotFound();
                    store.grants.Remove(input.Grant);
                    return Results.Text(share.Json, "application/json");
                }
            })
            .AllowAnonymous();
    }
}

record ShareInput(string Tool, JsonElement Result);

record ShareGrant(string Tool, string Grant);
