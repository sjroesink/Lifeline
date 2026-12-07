using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Life;

static class DetailedReportShare
{
    sealed record ApprovedPage<T>(string Tool, string Selection, int Page, T Result);
    sealed record EventResult(DateOnly From, DateOnly To, string Zone, string? Type, bool TextFiltered,
        bool IncludeValues, JournalEvent[] Events);

    internal static bool Series(JsonElement input)
    {
        const string prefix = "/series/";
        const string suffix = "/points?";
        if (ReportSharePolicy.Read<ApprovedPage<SeriesReading[]>>(input) is not { Tool: "get_series", Page: > 0,
                Selection: { } selection, Result: { Length: <= 1000 } rows }
            || !selection.StartsWith(prefix, StringComparison.Ordinal) || selection.Length <= prefix.Length + 36 + suffix.Length
            || !Guid.TryParseExact(selection.AsSpan(prefix.Length, 36), "D", out var source) || source == Guid.Empty
            || !selection.AsSpan(prefix.Length + 36).StartsWith(suffix, StringComparison.Ordinal)) return false;
        var query = QueryHelpers.ParseQuery(selection[(prefix.Length + 36 + suffix.Length - 1)..]);
        if (query.Count != 4 || !ReportSharePolicy.Single(query, "day", out var day)
            || !DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || !ReportSharePolicy.Single(query, "dataset", out var dataset) || string.IsNullOrWhiteSpace(dataset)
            || !ReportSharePolicy.Single(query, "metric", out var metric) || string.IsNullOrWhiteSpace(metric)
            || !ReportSharePolicy.Single(query, "unit", out var unit)) return false;
        return rows.All(row => row != null && row.Dataset == dataset && row.Unit == unit
            && (row.Value == null || double.IsFinite(row.Value.Value)));
    }

    internal static bool Events(JsonElement input) =>
        ReportSharePolicy.Read<ApprovedPage<EventResult>>(input) is { Tool: "search_events", Selection: "/entries/search", Page: > 0,
            Result: { Events: { Length: <= 50 } events } report }
        && !string.IsNullOrWhiteSpace(report.Zone) && (report.Type == null || !string.IsNullOrWhiteSpace(report.Type))
        && report.To.DayNumber - report.From.DayNumber is >= 0 and < 366
        && events.All(row => row != null && row.Id != Guid.Empty && row.TypeVersion > 0 && !string.IsNullOrWhiteSpace(row.Type)
            && !string.IsNullOrWhiteSpace(row.Label) && !string.IsNullOrWhiteSpace(row.Zone)
            && (report.Type == null || row.Type == report.Type)
            && (report.IncludeValues
                ? (row.ValuesTooLarge ? row.Values == null : row.Values is { ValueKind: JsonValueKind.Object })
                : row.Values == null && !row.ValuesTooLarge));
}
