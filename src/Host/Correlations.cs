using System.Data;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;

namespace Life;

static class Correlations
{
    internal const int MaximumLag = 7;
    internal const int MinimumPairs = 5;
    internal const int BlockDays = 7;
    internal const int BlockMinimumPairs = 4 * BlockDays;
    internal const int BootstrapRepeats = 1000;
    internal const int BootstrapMinimumRepeats = 950;
    internal const string Method = "spearman-calendar-v2";
    internal const string SeriesMethod = "spearman-series-day-median-v1";
    internal const string JournalMethod = "spearman-series-journal-calendar-v1";
    internal const string HeadacheMethod = "spearman-confirmed-headache-days-v1";
    internal const string SymptomMethod = "spearman-confirmed-symptom-days-v1";
    internal const string AdjustmentMethod = "partial-spearman-single-control-v1";
    internal const int MinimumAdjustedPairs = 10;
    const int MinimumSymptomGroup = 5;
    const int MaximumAxes = 6;

    record Pair(DateOnly XDay, DateOnly YDay, double X, double Y);

    record Cell(string X, string Y, int N, int Missing, double? Rho);

    record Interval(double Lower, double Upper, int BlockDays, int Replicates);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal sealed record SymptomDayCoverage(int Affected, int ConfirmedFree)
    {
        internal bool HasBothGroups => Affected >= MinimumSymptomGroup && ConfirmedFree >= MinimumSymptomGroup;
    }

    record CorrelationAxis(
        string? Recovery = null, Guid? Source = null, string? Dataset = null, string? Metric = null, string? Unit = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JournalCorrelationAxis? Journal = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Headache = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Symptom = null)
    {
        internal bool IsSymptom => Headache || Symptom != null;

        internal void Validate()
        {
            bool hasSource = Source != null || Dataset != null || Metric != null || Unit != null;
            if (IsSymptom)
            {
                if (!hasSource && Recovery == null && Journal == null && (Headache ? Symptom == null
                    : !string.IsNullOrWhiteSpace(Symptom) && Symptom.Length <= 8000)) return;
                throw new ArgumentException("Choose one journal symptom or headache as the axis.");
            }
            if (Journal != null && !hasSource && Recovery == null)
            {
                Journal.Validate();
                return;
            }
            if (Journal == null && Recovery != null && RecoveryDay.Units.ContainsKey(Recovery) && !hasSource) return;
            if (Journal == null && Recovery == null && Source.HasValue && Source != Guid.Empty
                && !string.IsNullOrWhiteSpace(Dataset) && !string.IsNullOrWhiteSpace(Metric) && Unit != null) return;
            throw new ArgumentException("Select one recovery metric, source series, journal field or symptom axis.");
        }
    }

    record CorrelationControl(CorrelationAxis Axis, bool OnOutcomeDay = false);
    record CorrelationSelection(CorrelationAxis X, CorrelationAxis Y, DateOnly End, int Days, int Lag,
        bool IncludeJournalPeriods = false, bool IncludeDailyChanges = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CorrelationControl? Control = null);
    record SeriesCorrelationSummary(CorrelationAxis X, CorrelationAxis Y, DateOnly From, DateOnly End, int Lag,
        string Zone, string Method, int N, int Missing, double? Rho, Interval? Interval,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SymptomDayCoverage? HeadacheX = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SymptomDayCoverage? HeadacheY = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SymptomDayCoverage? SymptomX = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SymptomDayCoverage? SymptomY = null);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    record SensitivityRow(int N, int Excluded, double? Rho);
    record CorrelationSensitivity(SensitivityRow WithoutIllness, SensitivityRow WithoutVacation, SensitivityRow WithoutEither);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    record DailyChangeComparison(string Method, int N, int Missing, double? LevelRho, double? ChangeRho, Pair[] Points);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    record ControlledPair(DateOnly XDay, DateOnly YDay, DateOnly ControlDay, double X, double Y, double Control);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    record CorrelationAdjustment(string Method, int N, int MissingControl, int MinimumPairs,
        double? UnadjustedRho, double? AdjustedRho, ControlledPair[] Points);
    record SeriesCorrelationReport(SeriesCorrelationSummary Summary, Pair[] Points,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CorrelationSensitivity? Sensitivity = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DailyChangeComparison? DailyChanges = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CorrelationAdjustment? Adjustment = null);
    record SeriesMatrixSelection(CorrelationAxis[] Axes, DateOnly End, int Days, int Lag);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    record MatrixCell(int Row, int Column, int N, int Missing, double? Rho);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    record SeriesMatrixReport(DateOnly From, DateOnly End, int Lag, string Zone, string Method, MatrixCell[] Cells);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/analyses/series-correlation", async (CorrelationSelection input, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
        {
            if (input.X == null || input.Y == null) throw new ArgumentException("Select both axes.");
            input.X.Validate();
            input.Y.Validate();
            if (input.IncludeDailyChanges && (input.X.IsSymptom || input.Y.IsSymptom))
                throw new ArgumentException("Select two numeric series to compare daily changes.");
            var axes = new List<CorrelationAxis> { input.X, input.Y };
            if (input.Control is { } control)
            {
                if (control.Axis == null || control.Axis.IsSymptom || axes.Contains(control.Axis) || input.X == input.Y)
                    throw new ArgumentException("Choose a third, distinct numeric series to adjust the correlation.");
                control.Axis.Validate();
                axes.Add(control.Axis);
            }
            ValidateRange(input.Days, input.Lag);
            var from = input.End.AddDays(1 - input.Days);
            var (values, journalPeriods) = await LoadAxes(db, axes.ToArray(), from, input.End, zone, ct, input.IncludeJournalPeriods);
            var left = values[input.X];
            var right = values[input.Y];
            var pairs = Match(input.Days, from, i => left[i], i => right[i], input.Lag);
            var groupsX = input.X.IsSymptom ? SymptomGroups(pairs, left: true) : null;
            var groupsY = input.Y.IsSymptom ? SymptomGroups(pairs, left: false) : null;
            var rho = Coefficient(pairs, groupsX, groupsY);
            var missing = input.Days - input.Lag - pairs.Length;
            var interval = rho.HasValue && missing == 0 && groupsX == null && groupsY == null ? Bootstrap(pairs) : null;
            var sensitivity = journalPeriods == null ? null : WithoutJournalPeriods(pairs, journalPeriods, input.X.IsSymptom, input.Y.IsSymptom);
            var changes = input.IncludeDailyChanges ? CompareDailyChanges(pairs, Math.Max(0, input.Days - input.Lag - 1)) : null;
            var adjustment = input.Control == null ? null : Adjust(pairs, values[input.Control.Axis], from,
                input.Control.OnOutcomeDay, input.X.IsSymptom, input.Y.IsSymptom);
            return Results.Ok(new SeriesCorrelationReport(new(input.X, input.Y, from, input.End, input.Lag, zone.Id,
                MethodFor([input.X, input.Y]), pairs.Length, missing, rho, interval,
                HeadacheX: input.X.Headache ? groupsX : null, HeadacheY: input.Y.Headache ? groupsY : null,
                SymptomX: input.X.Symptom != null ? groupsX : null, SymptomY: input.Y.Symptom != null ? groupsY : null),
                pairs, sensitivity, changes, adjustment));
        }).Produces<SeriesCorrelationReport>().Produces(400)
            .WithDescription("Compare two series with a calendar-day lag. Optional results compare exclusions, paired daily changes or rank correlations adjusted for one numeric series on matching dates.");
        api.MapPost("/analyses/series-correlation-matrix", async (
            SeriesMatrixSelection input, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
        {
            if (input.Axes == null || input.Axes.Length is < 2 or > MaximumAxes
                || input.Axes.Any(axis => axis == null)
                || input.Axes.Select(axis => axis with { Symptom = axis.Symptom?.Trim().ToUpperInvariant() }).Distinct().Count() != input.Axes.Length)
                throw new ArgumentException("Select two to six distinct correlation metrics.");

            ValidateRange(input.Days, input.Lag);
            foreach (var axis in input.Axes) axis.Validate();
            var from = input.End.AddDays(1 - input.Days);
            var (values, _) = await LoadAxes(db, input.Axes, from, input.End, zone, ct);
            var cells = new List<MatrixCell>(input.Axes.Length * input.Axes.Length);
            for (var row = 0; row < input.Axes.Length; row++)
            for (var column = 0; column < input.Axes.Length; column++)
            {
                var left = values[input.Axes[row]];
                var right = values[input.Axes[column]];
                var pairs = Match(input.Days, from, i => left[i], i => right[i], input.Lag);
                var groupsX = input.Axes[row].IsSymptom ? SymptomGroups(pairs, left: true) : null;
                var groupsY = input.Axes[column].IsSymptom ? SymptomGroups(pairs, left: false) : null;
                cells.Add(new(row, column, pairs.Length, input.Days - input.Lag - pairs.Length, Coefficient(pairs, groupsX, groupsY)));
            }
            return Results.Ok(new SeriesMatrixReport(from, input.End, input.Lag, zone.Id, MethodFor(input.Axes), cells.ToArray()));
        }).Produces<SeriesMatrixReport>().Produces(400);
        api.MapGet(
            "/analyses/correlation-matrix",
            async (DateOnly end, int days, int lag, NpgsqlDataSource db, TimeZoneInfo zone) =>
            {
                var rows = await Load(db, end, days, lag);
                var from = end.AddDays(1 - days);
                var cells = new List<Cell>();
                foreach (var x in RecoveryDay.Units.Keys)
                foreach (var y in RecoveryDay.Units.Keys)
                {
                    var pairs = Match(rows, from, x, y, lag);
                    cells.Add(Summarize(x, y, pairs, days - lag));
                }
                return Results.Ok(
                    new
                    {
                        from,
                        end,
                        lag,
                        zone = zone.Id,
                        method = Method,
                        metrics = RecoveryDay.Units.Keys,
                        cells,
                    }
                );
            }
        );
        api.MapGet(
            "/analyses/correlation",
            async (
                string x,
                string y,
                DateOnly end,
                int days,
                int lag,
                bool? detail,
                NpgsqlDataSource db,
                TimeZoneInfo zone
            ) =>
            {
                if (!RecoveryDay.Units.ContainsKey(x) || !RecoveryDay.Units.ContainsKey(y))
                    throw new ArgumentException("Choose two known metrics.");
                var rows = await Load(db, end, days, lag);
                var from = end.AddDays(1 - days);
                var pairs = Match(rows, from, x, y, lag);
                var cell = Summarize(x, y, pairs, days - lag);
                var interval = cell.Rho.HasValue && cell.Missing == 0 ? Bootstrap(pairs) : null;
                var summary = new
                {
                    x,
                    y,
                    from,
                    end,
                    lag,
                    zone = zone.Id,
                    method = Method,
                    cell.N,
                    cell.Missing,
                    cell.Rho,
                    interval,
                };
                if (detail == true)
                    return Results.Ok(new { summary, points = pairs });
                return Results.Ok(summary);
            }
        );
    }

    static async Task<RecoveryDay[]> Load(NpgsqlDataSource db, DateOnly end, int days, int lag)
    {
        ValidateRange(days, lag);
        await using var connection = await db.OpenConnectionAsync();
        return await RecoveryDay.Load(connection, end.AddDays(1 - days), end);
    }

    static async Task<(Dictionary<CorrelationAxis, double?[]> Values, Dictionary<DateOnly, JournalPeriods.Flags>? JournalPeriods)> LoadAxes(
        NpgsqlDataSource db, CorrelationAxis[] axes, DateOnly from, DateOnly end, TimeZoneInfo zone, CancellationToken ct,
        bool includeJournalPeriods = false)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var recovery = axes.Any(axis => axis.Recovery != null) ? await RecoveryDay.Load(connection, from, end, tx, ct) : [];
        var values = new Dictionary<CorrelationAxis, double?[]>();
        foreach (var axis in axes.Distinct())
        {
            if (axis.Recovery is string metric)
            {
                values.Add(axis, recovery.Select(day => day.Value(metric)).ToArray());
                continue;
            }
            if (axis.Journal is { } journal)
            {
                values.Add(axis, (await JournalCorrelation.Read(connection, tx, journal, from, end, zone, ct)).Values);
                continue;
            }
            if (axis.IsSymptom)
            {
                var symptom = axis.Symptom?.Trim();
                var symptomatic = await JournalStudyOutcomes.SymptomaticDays(connection, tx, from, end, zone, symptom, ct);
                var days = await connection.QueryAsync<double?>(new CommandDefinition(
                    "SELECT value / 100 FROM (" + JournalStudyOutcomes.SymptomQuery(symptom != null) + ") d ORDER BY day",
                    new { from, to = end, zone = zone.Id, symptomatic, symptom }, tx, cancellationToken: ct));
                values.Add(axis, days.ToArray());
                continue;
            }
            var medians = await connection.QueryAsync<double?>(new CommandDefinition(
                "SELECT median FROM (" + DailySeries.Query + ") d ORDER BY day",
                new { axis.Source, axis.Metric, axis.Dataset, axis.Unit, from, to = end }, tx, cancellationToken: ct));
            values.Add(axis, medians.ToArray());
        }
        var periods = includeJournalPeriods ? await JournalPeriods.Read(connection, tx, from, end, zone, DateTime.UtcNow, ct) : null;
        await tx.CommitAsync(ct);
        return (values, periods);
    }

    internal static void ValidateRange(int days, int lag)
    {
        if (days is < 7 or > 366 || lag is < 0 or > MaximumLag)
            throw new ArgumentException("Select 7 to 366 days and a lag between 0 and 7 days.");
    }

    static Pair[] Match(RecoveryDay[] rows, DateOnly from, string x, string y, int lag) =>
        Match(rows.Length, from, i => rows[i].Value(x), i => rows[i].Value(y), lag);

    static Pair[] Match(int days, DateOnly from, Func<int, double?> x, Func<int, double?> y, int lag)
    {
        var pairs = new List<Pair>();
        for (var i = 0; i < days - lag; i++)
        {
            if (x(i) is double left && y(i + lag) is double right && double.IsFinite(left) && double.IsFinite(right))
                pairs.Add(new Pair(from.AddDays(i), from.AddDays(i + lag), left, right));
        }
        return pairs.ToArray();
    }

    static Cell Summarize(string x, string y, Pair[] pairs, int possible) =>
        new(
            x,
            y,
            pairs.Length,
            possible - pairs.Length,
            Coefficient(pairs)
        );

    static string MethodFor(CorrelationAxis[] axes) => axes.Any(axis => axis.Symptom != null) ? SymptomMethod
        : axes.Any(axis => axis.Headache) ? HeadacheMethod
        : axes.Any(axis => axis.Journal != null) ? JournalMethod : SeriesMethod;

    static SymptomDayCoverage SymptomGroups(Pair[] pairs, bool left)
    {
        var affected = pairs.Count(pair => (left ? pair.X : pair.Y) == 1);
        return new(affected, pairs.Length - affected);
    }

    static double? Coefficient(Pair[] pairs, SymptomDayCoverage? groupsX = null, SymptomDayCoverage? groupsY = null) =>
        pairs.Length >= MinimumPairs && groupsX?.HasBothGroups != false && groupsY?.HasBothGroups != false
            ? Statistics.Spearman(pairs.Select(p => (p.X, p.Y)).ToArray()) : null;

    static CorrelationSensitivity WithoutJournalPeriods(Pair[] pairs, Dictionary<DateOnly, JournalPeriods.Flags> periods,
        bool symptomX, bool symptomY)
    {
        SensitivityRow Exclude(Func<JournalPeriods.Flags, bool> flagged)
        {
            bool Excluded(DateOnly day) => periods.TryGetValue(day, out var flags) && flagged(flags);
            var selected = pairs.Where(pair => !Excluded(pair.XDay) && !Excluded(pair.YDay)).ToArray();
            return new(selected.Length, pairs.Length - selected.Length,
                Coefficient(selected, symptomX ? SymptomGroups(selected, left: true) : null,
                    symptomY ? SymptomGroups(selected, left: false) : null));
        }

        return new(Exclude(flags => flags.Illness), Exclude(flags => flags.Vacation),
            Exclude(flags => flags.Illness || flags.Vacation));
    }

    static DailyChangeComparison CompareDailyChanges(Pair[] pairs, int possible)
    {
        var levels = new List<Pair>();
        var changes = new List<Pair>();
        // The fixed lag makes consecutive X dates sufficient to establish consecutive Y dates.
        for (var index = 1; index < pairs.Length; index++)
        {
            var current = pairs[index];
            var previous = pairs[index - 1];
            if (current.XDay.DayNumber - previous.XDay.DayNumber != 1) continue;
            var x = current.X - previous.X;
            var y = current.Y - previous.Y;
            if (!double.IsFinite(x) || !double.IsFinite(y)) continue;
            levels.Add(current);
            changes.Add(current with { X = x, Y = y });
        }
        var points = changes.ToArray();
        return new("spearman-matched-first-differences-v1", points.Length, possible - points.Length,
            Coefficient(levels.ToArray()), Coefficient(points), points);
    }

    static CorrelationAdjustment Adjust(Pair[] pairs, double?[] control, DateOnly from, bool onOutcomeDay,
        bool symptomX, bool symptomY)
    {
        var included = new List<ControlledPair>();
        foreach (var pair in pairs)
        {
            var day = onOutcomeDay ? pair.YDay : pair.XDay;
            if (control[day.DayNumber - from.DayNumber] is double value && double.IsFinite(value))
                included.Add(new(pair.XDay, pair.YDay, day, pair.X, pair.Y, value));
        }
        bool HasBothGroups(int affected) => new SymptomDayCoverage(affected, included.Count - affected).HasBothGroups;
        var usable = included.Count >= MinimumAdjustedPairs &&
            (!symptomX || HasBothGroups(included.Count(pair => pair.X == 1))) &&
            (!symptomY || HasBothGroups(included.Count(pair => pair.Y == 1)));
        var (unadjusted, adjusted) = usable
            ? Statistics.SpearmanWithControl(included.Select(pair => (pair.X, pair.Y, pair.Control)).ToArray())
            : (null, null);
        return new(AdjustmentMethod, included.Count, pairs.Length - included.Count, MinimumAdjustedPairs,
            unadjusted, adjusted, included.ToArray());
    }

    static Interval? Bootstrap(Pair[] pairs)
    {
        if (pairs.Length < BlockMinimumPairs)
            return null;
        var random = new Random(137);
        var sample = new (double X, double Y)[pairs.Length];
        var estimates = new List<double>(BootstrapRepeats);
        for (var i = 0; i < BootstrapRepeats; i++)
        {
            for (var offset = 0; offset < sample.Length; offset += BlockDays)
            {
                var start = random.Next(pairs.Length - BlockDays + 1);
                for (var j = 0; j < Math.Min(BlockDays, sample.Length - offset); j++)
                {
                    var pair = pairs[start + j];
                    sample[offset + j] = (pair.X, pair.Y);
                }
            }
            if (Statistics.Spearman(sample) is double rho)
                estimates.Add(rho);
        }
        if (estimates.Count < BootstrapMinimumRepeats)
            return null;
        estimates.Sort();
        return new Interval(
            estimates[(int)Math.Ceiling(estimates.Count * .025) - 1],
            estimates[(int)Math.Ceiling(estimates.Count * .975) - 1],
            BlockDays,
            estimates.Count
        );
    }
}
