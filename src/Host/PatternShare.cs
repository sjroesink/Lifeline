using System.Text.Json;
using System.Text.Json.Serialization;

namespace Life;

static class PatternShare
{
    internal const string ToolName = "summarize_patterns";
    private const string SelectionName = "series-pattern";
    private static readonly JsonSerializerOptions StrictJson = new(Database.Json)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
    };

    private sealed record Preview(string Tool, string Selection, PatternResult Result);
    private sealed record PatternResult(string Method, string Source, string Dataset, string Metric, string Unit,
        DateOnly From, DateOnly To, string Zone, int MinimumDays, int Band, SeriesPatternCell[] Cells);

    internal static void Validate(JsonElement input)
    {
        Preview? preview;
        try { preview = input.Deserialize<Preview>(StrictJson); }
        catch (JsonException) { throw InvalidReport(); }
        if (preview is not { Tool: ToolName, Selection: SelectionName, Result: { } report }
            || report.Method != SeriesPatterns.Method || report.MinimumDays != SeriesPatterns.MinimumDays
            || report.Band is < -1 or > 3 || report.Cells is not { Length: 7 }
            || string.IsNullOrWhiteSpace(report.Source) || string.IsNullOrWhiteSpace(report.Dataset)
            || string.IsNullOrWhiteSpace(report.Metric) || report.Unit == null || string.IsNullOrWhiteSpace(report.Zone))
            throw InvalidReport();
        PeriodReports.ValidateRange(report.From, report.To);

        int[] daysByWeekday = new int[7];
        int span = report.To.DayNumber - report.From.DayNumber + 1;
        for (int day = 0; day < span; day++)
            daysByWeekday[((int)report.From.DayOfWeek + 6 + day) % 7]++;

        for (int index = 0; index < daysByWeekday.Length; index++)
        {
            var cell = report.Cells[index];
            if (cell == null || cell.Weekday != index + 1 || cell.Band != report.Band || cell.Possible != daysByWeekday[index]
                || cell.Reported < 0 || cell.Excluded < 0 || cell.Excluded > cell.Possible
                || cell.Reported > cell.Possible - cell.Excluded || !ValidQuartiles(cell))
                throw InvalidReport();
        }
    }

    private static bool ValidQuartiles(SeriesPatternCell cell)
    {
        if (cell.Reported < SeriesPatterns.MinimumDays)
            return cell.Lower == null && cell.Median == null && cell.Upper == null;
        return cell.Lower is double lower && cell.Median is double median && cell.Upper is double upper
            && double.IsFinite(lower) && double.IsFinite(median) && double.IsFinite(upper)
            && lower <= median && median <= upper;
    }

    private static ArgumentException InvalidReport() => new("Share exactly one aggregate weekday pattern and time band.");
}
