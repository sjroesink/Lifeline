using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Life;

static class PeriodComparisonShare
{
    internal const string ToolName = "compare_periods";
    const string RecoveryPath = "/analyses/periods?";
    const string CaffeinePath = "/analyses/compare?";
    sealed record Preview(string Tool, string Selection, JsonElement Result);
    sealed record JournalPeriod(DateOnly From, DateOnly To, int Days, int N, int Missing, double? Median, double? Mean);
    sealed record JournalReport(string Method, string Zone, int MinimumDays, string Label, string Aggregation, string Unit,
        JournalPeriod Selected, JournalPeriod Reference, double? MedianChange);
    sealed record SeriesReport(string Method, string Zone, int MinimumDays, string Source, string Metric, string Dataset, string Unit,
        PeriodReports.Period Selected, PeriodReports.Period Reference, PeriodReports.Difference[] Differences);
    sealed record RecoveryReport(string Method, string Zone, int MinimumDays, JsonElement? Series,
        PeriodReports.Period Selected, PeriodReports.Period Reference, PeriodReports.Difference[] Differences);
    sealed record CaffeineSummary(string Method, string Zone, string Outcome, string Unit, string Cutoff, CaffeineGroup[] Groups,
        double? Difference, double? DifferenceMinutes, int DaysWithoutOutcome, DateOnly? End = null, int? Days = null);
    sealed record FoodExclusions(int Conflicting, int MissingControl, int Clock, int MissingDiary, int UnknownMeals);
    sealed record FoodSummary(string Method, DateOnly From, DateOnly End, string Zone, int Hours, int ControlDaysEarlier,
        string Ingredient, int OnsetDays, int EligiblePairs, int OnsetOnly, int ControlOnly, int Both, int Neither,
        double? DifferencePoints, FoodExclusions Exclusions, string? Symptom = null);

    internal static bool IsValid(JsonElement input)
    {
        try
        {
            var preview = Read<Preview>(input);
            return preview is { Tool: ToolName, Selection: { } selection } && (selection switch
            {
                "journal-periods" => ValidJournal(Read<JournalReport>(preview.Result)),
                "series" => ValidSeries(Read<SeriesReport>(preview.Result)),
                "recovery" => ValidRecovery(Read<RecoveryReport>(preview.Result), null),
                "caffeine-sleep" => ValidCaffeine(Read<CaffeineSummary>(preview.Result), null),
                "matched-food-windows" => ValidFood(Read<FoodSummary>(preview.Result)),
                _ when selection.StartsWith(RecoveryPath, StringComparison.Ordinal) =>
                    ValidRecovery(Read<RecoveryReport>(preview.Result), selection[(RecoveryPath.Length - 1)..]),
                _ when selection.StartsWith(CaffeinePath, StringComparison.Ordinal) =>
                    ValidCaffeine(Read<CaffeineSummary>(preview.Result), selection[(CaffeinePath.Length - 1)..]),
                _ => false,
            });
        }
        catch (JsonException) { return false; }
    }

    static T? Read<T>(JsonElement input) => input.Deserialize<T>(ReportShares.StrictPreviewJson);

    static bool ValidJournal(JournalReport? report) => report is { Selected: { } selected, Reference: { } reference }
        && ValidCommon(report.Method, PeriodReports.JournalMethod, report.Zone, report.MinimumDays)
        && ValidLabel(report.Label, 600) && ValidUnit(report.Unit) && report.Aggregation is "median" or "sum" or "confirmed-sum"
        && reference.To < selected.From && ValidDays(selected.From, selected.To, selected.Days)
        && ValidDays(reference.From, reference.To, reference.Days)
        && ValidStatistics(selected.Days, selected.N, selected.Missing, selected.Median, selected.Mean)
        && ValidStatistics(reference.Days, reference.N, reference.Missing, reference.Median, reference.Mean)
        && report.MedianChange == PeriodReports.MedianChange(selected.Median, reference.Median);

    static bool ValidSeries(SeriesReport? report) => report != null
        && ValidCommon(report.Method, PeriodReports.SeriesMethod, report.Zone, report.MinimumDays)
        && ValidLabel(report.Source, 600) && ValidLabel(report.Dataset, 600) && ValidLabel(report.Metric, 600) && ValidUnit(report.Unit)
        && report.Selected?.Metrics is [{ } metric] && metric.Key == report.Metric && metric.Unit == report.Unit
        && ValidPeriods(report.Selected, report.Reference, report.Differences);

    static bool ValidRecovery(RecoveryReport? report, string? selection)
    {
        if (report is not { Series: null } || !ValidCommon(report.Method, PeriodReports.RecoveryMethod, report.Zone, report.MinimumDays)
            || !ValidPeriods(report.Selected, report.Reference, report.Differences)
            || report.Selected.Metrics.Length is not (1 or 4)
            || report.Selected.Metrics.Any(metric => RecoveryDay.Units.GetValueOrDefault(metric.Key) != metric.Unit))
            return false;
        if (selection == null) return true;
        var query = QueryHelpers.ParseQuery(selection);
        bool Matches(string key, DateOnly day) => query.TryGetValue(key, out var value) && value.Count == 1 && value[0] == DateStamp(day);
        return report.Selected.Metrics.Length == 4 && query.Count == 4
            && Matches("from", report.Selected.From) && Matches("to", report.Selected.To)
            && Matches("referenceFrom", report.Reference.From) && Matches("referenceTo", report.Reference.To);
    }

    static bool ValidPeriods(PeriodReports.Period? selected, PeriodReports.Period? reference, PeriodReports.Difference[]? changes)
    {
        if (selected is not { Metrics: { } latest } || reference is not { Metrics: { } earlier } || changes == null
            || latest.Length is < 1 or > 4 || earlier.Length != latest.Length || changes.Length != latest.Length
            || reference.To >= selected.From || !ValidDays(selected.From, selected.To, selected.Days)
            || !ValidDays(reference.From, reference.To, reference.Days)) return false;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < latest.Length; i++)
        {
            var x = latest[i]; var y = earlier[i]; var change = changes[i];
            if (x == null || y == null || change == null || !ValidLabel(x.Key, 600) || !keys.Add(x.Key) || !ValidUnit(x.Unit)
                || x.Key != y.Key || x.Unit != y.Unit || change.Key != x.Key || change.Unit != x.Unit
                || !ValidStatistics(selected.Days, x.N, x.Missing, x.Median, x.Mean)
                || !ValidStatistics(reference.Days, y.N, y.Missing, y.Median, y.Mean)
                || change.MedianChange != PeriodReports.MedianChange(x.Median, y.Median)) return false;
        }
        return true;
    }

    static bool ValidCaffeine(CaffeineSummary? report, string? selection)
    {
        if (report is not { Method: CaffeineSleep.Method, Groups: { Length: <= 3 } } || !ValidLabel(report.Zone, 100)
            || (report.Outcome, report.Unit) is not (("duration", "s") or ("score", "points"))
            || !TimeOnly.TryParseExact(report.Cutoff, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return false;
        var end = report.End;
        var days = report.Days;
        if (selection != null)
        {
            var query = QueryHelpers.ParseQuery(selection);
            if (end != null || days != null || query.Count != 2 || !query.TryGetValue("end", out var date) || date.Count != 1
                || !query.TryGetValue("days", out var count) || count.Count != 1
                || !DateOnly.TryParseExact(date[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDay)
                || !int.TryParse(count[0], NumberStyles.None, CultureInfo.InvariantCulture, out var dayCount)) return false;
            end = endDay;
            days = dayCount;
        }
        if (end == null || days is not (>= 1 and <= 366) || end.Value.DayNumber + 1 < days
            || report.DaysWithoutOutcome < 0 || report.DaysWithoutOutcome > days
            || report.Groups.Any(group => group == null || group.Exposure is not ("late" or "without" or "unknown")
                || group.Count < 1 || group.Count > days || !double.IsFinite(group.Median)
                || (report.Outcome == "score" && group.Median is < 0 or > 100))
            || report.Groups.Select(group => group.Exposure).Distinct().Count() != report.Groups.Length
            || report.Groups.Sum(group => group.Count) + report.DaysWithoutOutcome != days) return false;
        var late = report.Groups.SingleOrDefault(group => group.Exposure == "late" && group.Count >= PeriodReports.MinimumDays);
        var without = report.Groups.SingleOrDefault(group => group.Exposure == "without" && group.Count >= PeriodReports.MinimumDays);
        var difference = PeriodReports.MedianChange(late?.Median, without?.Median);
        return report.Difference == difference && report.DifferenceMinutes == (report.Outcome == "duration" ? difference / 60 : null);
    }

    static bool ValidFood(FoodSummary? report)
    {
        if (report is not { Exclusions: { } e } || report.Method is not (FoodSymptom.HeadacheMethod or FoodSymptom.NamedMethod)
            || (report.Symptom != null && (report.Method != FoodSymptom.NamedMethod || !ValidLabel(report.Symptom, 8000)))
            || !ValidLabel(report.Ingredient, 150) || !ValidLabel(report.Zone, 100) || report.Hours is not (6 or 24)
            || report.ControlDaysEarlier != FoodSymptom.ControlDaysEarlier || report.OnsetDays < 0 || report.OnsetDays > report.End.DayNumber - report.From.DayNumber + 1
            || report.End.DayNumber - report.From.DayNumber is < 0 or >= 366 || report.EligiblePairs <= 0 || report.EligiblePairs > report.OnsetDays)
            return false;
        var pairedCounts = new[] { report.OnsetOnly, report.ControlOnly, report.Both, report.Neither };
        var excluded = report.OnsetDays - report.EligiblePairs;
        if (pairedCounts.Any(value => value < 0 || value > report.EligiblePairs) || pairedCounts.Sum() != report.EligiblePairs
            || e.Conflicting < 0 || e.MissingControl < 0 || e.Clock < 0 || e.MissingDiary < 0 || e.UnknownMeals < 0
            || (long)e.Conflicting + e.MissingControl + e.Clock + Math.Max(e.MissingDiary, e.UnknownMeals) > excluded
            || (long)e.Conflicting + e.MissingControl + e.Clock + e.MissingDiary + e.UnknownMeals < excluded) return false;
        return report.DifferencePoints == (report.EligiblePairs >= FoodSymptom.MinimumPairs
            ? 100.0 * (report.OnsetOnly - report.ControlOnly) / report.EligiblePairs : null);
    }

    static string DateStamp(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    static bool ValidCommon(string method, string expected, string zone, int minimumDays) =>
        method == expected && ValidLabel(zone, 100) && minimumDays == PeriodReports.MinimumDays;
    internal static bool ValidDays(DateOnly from, DateOnly to, int days) => days is >= 1 and <= 366 && days == to.DayNumber - from.DayNumber + 1;
    static bool ValidLabel(string? value, int maximum) => !string.IsNullOrWhiteSpace(value) && value.Length <= maximum;
    static bool ValidUnit(string? unit) => unit is { Length: <= 600 };
    internal static bool ValidStatistics(int days, int n, int missing, double? median, double? mean) => n >= 0 && n <= days && missing == days - n
        && (n < PeriodReports.MinimumDays ? median == null && mean == null
            : median is double middle && mean is double average && double.IsFinite(middle) && double.IsFinite(average));
}
