using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace Life;

static class ReportSharePolicy
{
    sealed record Preview<T>(string Tool, string Selection, T Result);
    sealed record MetricCatalogRow(Guid Source, string Label, string Metric, string Unit, DateOnly First, DateOnly Last);
    sealed record CoverageCounts(int Populated, int Empty, int Unsupported, int Unimported, int Excluded);
    sealed record DatasetCoverage(string Dataset, int Populated, int Empty, int Unsupported, long Records);
    sealed record Coverage(string Method, Guid Source, string Zone, DateOnly From, DateOnly To, int Days,
        CoverageCounts Counts, DatasetCoverage[] Datasets);
    sealed record RecoverySummary(string Method, JsonElement? Series, string Zone, int MinimumDays,
        PeriodReports.Period Selected, PeriodReports.Period? Reference, PeriodReports.Difference[]? Differences);
    sealed record NutritionSummary(string Method, string Nutrient, string Unit, DateOnly From, DateOnly To, string Zone,
        double? DailyMean, int CompleteDays, int DaysInPeriod, int CompleteDaysWithEstimates);
    sealed record JournalSummary(string Method, string Type, int Version, DateOnly From, DateOnly To, string Zone,
        long Entries, long DaysWithEntries, long Amounts, string? Total, long MissingChoice, string? Field = null,
        string? Choice = null, string? Value = null, string? Unit = null, string? FromClock = null,
        string? UntilClock = null, bool? StrictStart = null);
    sealed record SeriesSummary(string Method, string Source, string Dataset, string Metric, string Unit, DateOnly From,
        DateOnly To, string Zone, string Operation, double? Value, string ResultUnit, long Records, long Numeric,
        long DaysWithRecords, long DaysWithNumbers, string? FromClock = null, string? UntilClock = null, bool? StrictStart = null);
    sealed record StudySensitivity(StudySummary Baseline, StudySummary Intervention, double? Difference);
    sealed record StudyReport(Guid Id, int Version, string Outcome, string Unit, string DifferenceUnit,
        StudySummary Baseline, StudySummary Intervention, double? Difference, StudySensitivity Sensitivity,
        double[]? Uncertainty, string Method);

    internal static bool IsValid(string tool, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object) return false;
        try
        {
            switch (tool)
            {
                case PatternShare.ToolName: PatternShare.Validate(input); return true;
                case CalendarShare.ToolName: return CalendarShare.IsValid(input);
                case CorrelationShare.ToolName: CorrelationShare.Validate(input); return true;
                case PeriodComparisonShare.ToolName: return PeriodComparisonShare.IsValid(input);
                case WorkoutReports.ToolName: return WorkoutReports.ValidateShare(input);
                case "list_metrics": return ValidatePreview<MetricCatalogRow[]>(input, tool, (selection, rows) => selection == "/metrics"
                    && rows.All(row => row != null && row.Source != Guid.Empty && Present(row.Label) && Present(row.Metric)
                        && row.Unit != null && row.First <= row.Last));
                case "get_coverage": return input.TryGetProperty("method", out _)
                    ? Read<Coverage>(input) is { } coverage && ValidCoverage(coverage)
                    : ValidatePreview<Coverage>(input, tool, (selection, report) => ValidCoverage(report)
                        && MatchesQuery(selection, $"/connections/{report.Source:D}/coverage/summary",
                            ("from", DateStamp(report.From)), ("to", DateStamp(report.To))));
                case "detect_anomalies": return ValidatePreview<JsonElement>(input, tool, (selection, report) => selection == "series"
                    ? Read<AnomalyReports.SeriesAnomalySummary>(report) is { } series && ValidSeriesAnomaly(series)
                    : Read<AnomalyReports.AnomalySummary>(report) is { } recovery && ValidAnomaly(selection, recovery));
                case "summarize_period": return ValidatePreview<JsonElement>(input, tool, ValidSummary);
                case "analyze_experiment": return ValidatePreview<StudyReport>(input, tool, ValidStudy);
                case "get_series": return DetailedReportShare.Series(input);
                case "search_events": return DetailedReportShare.Events(input);
                default: return false;
            }
        }
        catch (Exception problem) when (problem is JsonException or ArgumentException) { return false; }
    }

    internal static T? Read<T>(JsonElement input) => input.Deserialize<T>(ReportShares.StrictPreviewJson);

    static bool ValidatePreview<T>(JsonElement input, string tool, Func<string, T, bool> validate) =>
        Read<Preview<T>>(input) is { Selection: { } selection, Result: { } report } preview
        && preview.Tool == tool && validate(selection, report);

    static bool ValidCoverage(Coverage report)
    {
        if (report is not { Method: "import-window-coverage-v1", Counts: { } counts, Datasets: { } datasets } || report.Source == Guid.Empty
            || !Present(report.Zone) || !PeriodComparisonShare.ValidDays(report.From, report.To, report.Days)
            || !CountDays(report.Days, counts.Populated, counts.Empty, counts.Unsupported, counts.Unimported, counts.Excluded)) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return datasets.All(row => row != null && Present(row.Dataset) && seen.Add(row.Dataset)
            && row.Populated >= 0 && row.Empty >= 0 && row.Unsupported >= 0
            && (long)row.Populated + row.Empty + row.Unsupported <= report.Days - counts.Excluded && row.Records >= row.Populated);
    }

    static bool ValidAnomaly(string selection, AnomalyReports.AnomalySummary report) =>
        report.Method == AnomalyReports.Method && report.Metric != null && RecoveryDay.Units.ContainsKey(report.Metric)
        && Present(report.Zone) && PeriodComparisonShare.ValidDays(report.From, report.End, report.Days)
        && report.Lookback == RecoveryBaseline.Lookback && report.MinimumReference == RecoveryBaseline.MinimumReference
        && report.Threshold == AnomalyReports.Threshold
        && CountDays(report.Days, report.High, report.Low, report.Typical, report.Missing, report.Insufficient, report.ZeroMad)
        && (selection == report.Metric || MatchesQuery(selection, "/analyses/anomalies", ("end", DateStamp(report.End)),
            ("days", NumberStamp(report.Days)), ("metric", report.Metric)));

    static bool ValidSeriesAnomaly(AnomalyReports.SeriesAnomalySummary report) =>
        report.Method == AnomalyReports.SeriesMethod && report.Source != Guid.Empty && Present(report.Dataset)
        && Present(report.Metric) && report.Unit != null && Present(report.Zone)
        && PeriodComparisonShare.ValidDays(report.From, report.End, report.Days)
        && report.Lookback == RecoveryBaseline.Lookback && report.MinimumReference == RecoveryBaseline.MinimumReference
        && report.Threshold == AnomalyReports.Threshold
        && CountDays(report.Days, report.High, report.Low, report.Typical, report.Missing, report.Insufficient,
            report.ZeroMad, report.Excluded);

    static bool ValidSummary(string selection, JsonElement report) => selection switch
    {
        "series" => Read<SeriesSummary>(report) is { } series && ValidSeriesSummary(series),
        "meal-nutrition" => Read<NutritionSummary>(report) is { } nutrition && ValidNutrition(nutrition),
        "journal-total" => Read<JournalSummary>(report) is { } journal && ValidJournal(journal),
        _ => Read<RecoverySummary>(report) is { } recovery && ValidRecovery(selection, recovery),
    };

    static bool ValidRecovery(string selection, RecoverySummary report) =>
        report is { Method: PeriodReports.RecoveryMethod, MinimumDays: PeriodReports.MinimumDays, Series: null,
            Reference: null, Differences: null, Selected: { Metrics: { Length: 4 } metrics } period }
        && Present(report.Zone) && PeriodComparisonShare.ValidDays(period.From, period.To, period.Days)
        && metrics.All(metric => metric?.Key != null && RecoveryDay.Units.GetValueOrDefault(metric.Key) == metric.Unit
            && PeriodComparisonShare.ValidStatistics(period.Days, metric.N, metric.Missing, metric.Median, metric.Mean))
        && metrics.Select(metric => metric.Key).Distinct().Count() == metrics.Length
        && MatchesQuery(selection, "/analyses/periods", ("from", DateStamp(period.From)), ("to", DateStamp(period.To)));

    static bool ValidNutrition(NutritionSummary report) => report.Method == "meal-nutrition-v1" && Present(report.Zone)
        && (report.Nutrient, report.Unit) is (("kcal", "kcal") or ("protein" or "carbs" or "fat", "g"))
        && PeriodComparisonShare.ValidDays(report.From, report.To, report.DaysInPeriod)
        && report.CompleteDays >= 0 && report.CompleteDays <= report.DaysInPeriod
        && report.CompleteDaysWithEstimates >= 0 && report.CompleteDaysWithEstimates <= report.CompleteDays
        && (report.CompleteDays == 0 ? report.DailyMean == null : report.DailyMean is double mean && double.IsFinite(mean) && mean >= 0);

    static bool ValidJournal(JournalSummary report)
    {
        var days = report.To.DayNumber - report.From.DayNumber + 1;
        LocalClockWindow.Validate(report.FromClock, report.UntilClock, report.StrictStart);
        return report.Method == "journal-total-v1" && Present(report.Type) && report.Version >= 1 && Present(report.Zone)
            && days is >= 1 and <= 366 && report.Entries >= 0 && report.DaysWithEntries >= 0
            && report.DaysWithEntries <= Math.Min(days, report.Entries) && (report.Entries == 0) == (report.DaysWithEntries == 0)
            && report.Amounts >= 0 && report.Amounts <= report.Entries && report.MissingChoice >= 0
            && (report.Choice == null ? report.Value == null && report.MissingChoice == 0 : Present(report.Choice) && report.Value != null)
            && (report.Field == null ? report.Unit == null && report.Amounts == 0 : Present(report.Field) && Present(report.Unit))
            && (report.Amounts == 0 ? report.Total == null : report.Total != null
                && Regex.IsMatch(report.Total, @"\A-?[0-9]+(?:\.[0-9]+)?\z", RegexOptions.NonBacktracking));
    }

    static bool ValidSeriesSummary(SeriesSummary report)
    {
        var days = report.To.DayNumber - report.From.DayNumber + 1;
        LocalClockWindow.Validate(report.FromClock, report.UntilClock, report.StrictStart);
        return report.Method == "observed-series-summary-v1" && Present(report.Source) && Present(report.Dataset) && Present(report.Metric)
            && report.Unit != null && Present(report.Zone) && days is >= 1 and <= 366 && report.Records >= 0
            && report.Numeric >= 0 && report.Numeric <= report.Records && report.DaysWithRecords >= 0
            && report.DaysWithRecords <= Math.Min(days, report.Records) && (report.Records == 0) == (report.DaysWithRecords == 0)
            && report.DaysWithNumbers >= 0 && report.DaysWithNumbers <= Math.Min(report.DaysWithRecords, report.Numeric)
            && (report.Numeric == 0) == (report.DaysWithNumbers == 0)
            && (report.Operation == "count" ? report.Value == report.Records && report.ResultUnit == "records"
                : report.Operation is "mean" or "median" or "minimum" or "maximum" && report.ResultUnit == report.Unit
                    && (report.Numeric == 0 ? report.Value == null : report.Value is double value && double.IsFinite(value)));
    }

    static bool ValidStudy(string selection, StudyReport report)
    {
        if (report.Id == Guid.Empty || report.Version < 1 || report.Outcome == null || report.Unit == null
            || !MatchesQuery(selection, $"/experiments/{report.Id:D}/report", ("version", NumberStamp(report.Version)))
            || !ValidStudyArm(report.Baseline) || !ValidStudyArm(report.Intervention)
            || report.Baseline.Planned + report.Intervention.Planned > 730
            || report.Sensitivity == null || !ValidStudyArm(report.Sensitivity.Baseline) || !ValidStudyArm(report.Sensitivity.Intervention)
            || !SameStudyArm(report.Baseline, report.Sensitivity.Baseline) || !SameStudyArm(report.Intervention, report.Sensitivity.Intervention)
            || report.Difference != StudyDifference(report.Baseline, report.Intervention)
            || report.Sensitivity.Difference != StudyDifference(report.Sensitivity.Baseline, report.Sensitivity.Intervention)
            || (report.Uncertainty != null && !(report.Uncertainty is [var lower, var upper]
                && double.IsFinite(lower) && double.IsFinite(upper) && lower <= upper))) return false;
        return report.Outcome switch
        {
            "headache-days" => report.Method == Experiments.HeadacheMethod && report.Unit == "%" && report.DifferenceUnit == "percentage-points",
            "series" => report.Method == Experiments.SeriesMethod && report.DifferenceUnit == report.Unit,
            "journal" => Experiments.JournalFieldMethods.ContainsValue(report.Method) && report.DifferenceUnit == report.Unit,
            _ when JournalStudyOutcomes.Ratings.Contains(report.Outcome) => report.Method == Experiments.RatingMethod
                && report.Unit == "score" && report.DifferenceUnit == report.Unit,
            _ => report.Method == Experiments.RecoveryMethod && RecoveryDay.Units.GetValueOrDefault(report.Outcome) == report.Unit
                && report.DifferenceUnit == report.Unit,
        };
    }

    static bool ValidStudyArm(StudySummary? row) => row is { Planned: >= 1 and <= 730 }
        && row.Future >= 0 && row.Washout >= 0 && Math.Max(row.Future, row.Washout) <= row.Planned
        && row.Available >= 0 && row.Missing >= 0 && (long)row.Available + row.Missing <= row.Planned - Math.Max(row.Future, row.Washout)
        && row.Adherent >= 0 && row.Adherent <= row.Reported && row.Reported <= row.Available + row.Missing
        && (row.Available == 0 ? row.Mean == null : row.Mean is double mean && double.IsFinite(mean));

    static bool SameStudyArm(StudySummary all, StudySummary filtered) => all.Planned == filtered.Planned
        && all.Future == filtered.Future && all.Washout == filtered.Washout && all.Available >= filtered.Available
        && all.Missing >= filtered.Missing && all.Reported >= filtered.Reported && all.Adherent >= filtered.Adherent;

    static double? StudyDifference(StudySummary baseline, StudySummary intervention) =>
        baseline.Available >= 5 && intervention.Available >= 5 ? intervention.Mean - baseline.Mean : null;

    static bool CountDays(int days, params int[] counts) => counts.All(count => count >= 0) && counts.Sum(count => (long)count) == days;
    static bool Present(string? value) => !string.IsNullOrWhiteSpace(value);
    static string DateStamp(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    static string NumberStamp(int value) => value.ToString(CultureInfo.InvariantCulture);

    static bool MatchesQuery(string selection, string path, params (string Key, string Value)[] expected)
    {
        if (!selection.StartsWith(path + "?", StringComparison.Ordinal)) return false;
        var query = QueryHelpers.ParseQuery(selection[path.Length..]);
        return query.Count == expected.Length && expected.All(item => Single(query, item.Key, out var value) && value == item.Value);
    }

    internal static bool Single(Dictionary<string, StringValues> query, string key,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
    {
        value = query.TryGetValue(key, out var matches) && matches.Count == 1 ? matches[0] : null;
        return value != null;
    }
}
