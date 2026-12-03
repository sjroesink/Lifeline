using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Life;

static class HomeFields
{
    internal sealed record PreviewInput(string Token, string Entity, string? Attribute = null, string? UnitAttribute = null, string? FixedUnit = null);
    internal sealed record PreviewResult(string[] Attributes, string? Value, string Unit);

    internal static IResult UpstreamFailure(HttpStatusCode status)
    {
        var (code, error) = status switch
        {
            HttpStatusCode.Unauthorized => ("homeTokenRejected", "Home Assistant rejected the access token (HTTP 401)."),
            HttpStatusCode.Forbidden => ("homeAccessForbidden", "Home Assistant or its proxy denied access (HTTP 403)."),
            HttpStatusCode.NotFound => ("homeResourceMissing", "The requested Home Assistant API resource was not found (HTTP 404)."),
            _ => ("homeUpstreamFailure", "Home Assistant could not complete the request.")
        };
        // Keep upstream authentication distinct from the owner's Lifeline session.
        return Results.BadRequest(new { code, error });
    }

    static bool ValidKey(string key) => Regex.IsMatch(key, @"\A[A-Za-z0-9_]{1,128}\z");

    internal static void Validate(string kind, string? attribute, string? unitAttribute, string? fixedUnit)
    {
        if (attribute == null && unitAttribute == null && fixedUnit == null)
            return;
        if (kind != "ha" || attribute == null || !ValidKey(attribute)
            || unitAttribute != null && (!ValidKey(unitAttribute) || unitAttribute == attribute)
            || fixedUnit is { Length: > 32 } || fixedUnit?.Any(char.IsControl) == true)
            throw new ArgumentException("Check the Home Assistant attribute and unit.");
    }

    internal static string? NumericText(JsonElement value)
    {
        var text = value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => value.GetString(),
            _ => null
        };
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && double.IsFinite(number) ? text : null;
    }

    internal static string[] NumericNames(JsonElement attributes) =>
        attributes.ValueKind == JsonValueKind.Object
            ? attributes.EnumerateObject().Where(p => ValidKey(p.Name) && NumericText(p.Value) != null)
                .Select(p => p.Name).Order(StringComparer.Ordinal).ToArray()
            : [];

    internal static (string? State, string Unit) Reading(JsonElement row, string? attribute, string? unitAttribute, string? fixedUnit)
    {
        var state = row.String("state");
        var fields = row.Child("attributes");
        if (attribute == null) return (state, fields.String("unit_of_measurement") ?? "");
        var unit = unitAttribute == null ? null : fields.String(unitAttribute);
        if (state is null or "unknown" or "unavailable") return (state ?? "unknown", unit ?? fixedUnit ?? "");
        return (NumericText(fields.Child(attribute)) ?? "unknown", unit ?? fixedUnit ?? "");
    }

    internal static async Task<IResult> Preview(PreviewInput input, IConfiguration cfg, IHttpClientFactory clients, CancellationToken ct)
    {
        Sources.CheckEntity(input.Entity);
        Validate("ha", input.Attribute, input.UnitAttribute, input.FixedUnit);
        if (string.IsNullOrWhiteSpace(input.Token) || input.Token.Length > 8192)
            throw new ArgumentException("Enter a valid credential.");
        using var request = new HttpRequestMessage(HttpMethod.Get, Sources.HomeUrl(cfg) + "/api/states/" + input.Entity);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", input.Token.Trim());
        using var client = clients.CreateClient("sources");
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return UpstreamFailure(response.StatusCode);
            var row = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (row.String("entity_id") != input.Entity) return Results.BadRequest(new { error = "Home Assistant returned another entity." });
            var reading = Reading(row, input.Attribute, input.UnitAttribute, input.FixedUnit);
            return Results.Ok(new PreviewResult(NumericNames(row.Child("attributes")), reading.State, reading.Unit));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Results.BadRequest(new { error = "Home Assistant could not read this entity." });
        }
    }
}
