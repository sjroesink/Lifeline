using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Life;

static class CorrelationShare
{
    internal const string ToolName = "compute_correlation";
    private const string PairSelection = "series-correlation";
    private const string RecoveryRoute = "/analyses/correlation?";

    private sealed record Preview(string Tool, string Selection, Summary Result);
    private sealed record Summary(string X, string Y, DateOnly From, DateOnly End, int Lag, string Zone, string Method,
        int N, int Missing, double? Rho, Interval? Interval,
        Correlations.SymptomDayCoverage? HeadacheX = null, Correlations.SymptomDayCoverage? HeadacheY = null,
        Correlations.SymptomDayCoverage? SymptomX = null, Correlations.SymptomDayCoverage? SymptomY = null,
        Adjustment? Adjustment = null);
    private sealed record Interval(double Lower, double Upper, int BlockDays, int Replicates);
    private sealed record Adjustment(string Method, string Control, bool OnOutcomeDay, int N, int MissingControl,
        int MinimumPairs, double? UnadjustedRho, double? AdjustedRho);

    internal static void Validate(JsonElement input)
    {
        Preview? preview;
        try { preview = input.Deserialize<Preview>(ReportShares.StrictPreviewJson); }
        catch (JsonException) { throw InvalidReport(); }
        if (preview is not { Tool: ToolName, Selection: { } selection, Result: { } report }
            || !HasLabel(report.X, 500) || !HasLabel(report.Y, 500) || !HasLabel(report.Zone, 100))
            throw InvalidReport();

        var days = report.End.DayNumber - report.From.DayNumber + 1;
        Correlations.ValidateRange(days, report.Lag);
        var possible = days - report.Lag;
        if (report.N < 0 || report.N > possible || report.Missing != possible - report.N
            || (report.Rho is double rho && (report.N < Correlations.MinimumPairs || !ValidRho(rho)))
            || (report.Interval is { } interval && !ValidInterval(report, interval))
            || (report.Adjustment is { } adjustment && (selection != PairSelection || !ValidAdjustment(report, adjustment))))
            throw InvalidReport();

        var hasHeadache = report.HeadacheX != null || report.HeadacheY != null;
        var hasNamed = report.SymptomX != null || report.SymptomY != null;
        if (hasHeadache || hasNamed)
        {
            if (selection == PairSelection && report.Interval == null
                && report.Method == (hasNamed ? Correlations.SymptomMethod : Correlations.HeadacheMethod)
                && (report.HeadacheX == null || report.SymptomX == null) && (report.HeadacheY == null || report.SymptomY == null)
                && ValidSymptomCoverage(report.HeadacheX ?? report.SymptomX, report)
                && ValidSymptomCoverage(report.HeadacheY ?? report.SymptomY, report))
                return;
            throw InvalidReport();
        }
        if (selection == PairSelection && report.Method is Correlations.SeriesMethod or Correlations.JournalMethod)
            return;
        if (report.Method != Correlations.Method || !ValidRecoverySelection(selection, report, days))
            throw InvalidReport();
    }

    private static bool ValidSymptomCoverage(Correlations.SymptomDayCoverage? coverage, Summary report) =>
        coverage == null || (coverage.Affected >= 0 && coverage.ConfirmedFree >= 0
            && (long)coverage.Affected + coverage.ConfirmedFree == report.N
            && (report.Rho == null || coverage.HasBothGroups));

    private static bool ValidInterval(Summary report, Interval interval) =>
        report.Rho != null && report.Missing == 0 && report.N >= Correlations.BlockMinimumPairs
        && interval.BlockDays == Correlations.BlockDays
        && interval.Replicates is >= Correlations.BootstrapMinimumRepeats and <= Correlations.BootstrapRepeats
        && ValidRho(interval.Lower) && ValidRho(interval.Upper) && interval.Lower <= interval.Upper;

    private static bool ValidAdjustment(Summary report, Adjustment adjustment)
    {
        if (adjustment.Method != Correlations.AdjustmentMethod || !HasLabel(adjustment.Control, 500)
            || (adjustment.OnOutcomeDay && report.Lag == 0) || adjustment.MinimumPairs != Correlations.MinimumAdjustedPairs
            || adjustment.N < 0 || adjustment.N > report.N || adjustment.MissingControl != report.N - adjustment.N)
            return false;
        if (adjustment.N < adjustment.MinimumPairs || report.Rho == null)
            return adjustment.UnadjustedRho == null && adjustment.AdjustedRho == null;
        if (adjustment.N == report.N && adjustment.UnadjustedRho != report.Rho) return false;
        return (adjustment.UnadjustedRho == null || ValidRho(adjustment.UnadjustedRho.Value))
            && (adjustment.AdjustedRho == null || (adjustment.UnadjustedRho != null && ValidRho(adjustment.AdjustedRho.Value)));
    }

    private static bool ValidRecoverySelection(string selection, Summary report, int days)
    {
        if (!selection.StartsWith(RecoveryRoute, StringComparison.Ordinal)
            || !RecoveryDay.Units.ContainsKey(report.X) || !RecoveryDay.Units.ContainsKey(report.Y))
            return false;
        var query = QueryHelpers.ParseQuery(selection[(RecoveryRoute.Length - 1)..]);
        return query.Count == 5 && query.All(item => item.Value.Count == 1)
            && query.TryGetValue("x", out var x) && x[0] == report.X
            && query.TryGetValue("y", out var y) && y[0] == report.Y
            && query.TryGetValue("end", out var end) && end[0] == report.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            && query.TryGetValue("days", out var range) && range[0] == days.ToString(CultureInfo.InvariantCulture)
            && query.TryGetValue("lag", out var lag) && lag[0] == report.Lag.ToString(CultureInfo.InvariantCulture);
    }

    private static bool HasLabel(string? label, int maximum) =>
        !string.IsNullOrWhiteSpace(label) && label.Length <= maximum;

    private static bool ValidRho(double value) => value is >= -1 and <= 1;

    private static ArgumentException InvalidReport() => new("Share exactly one aggregate correlation result.");
}
