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
    internal const int MinimumHeadacheGroup = 5;
    const int MaximumAxes = 6;

    record Pair(DateOnly XDay, DateOnly YDay, double X, double Y);

    record Cell(string X, string Y, int N, int Missing, double? Rho);

    record Interval(double Lower, double Upper, int BlockDays, int Replicates);
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal sealed record HeadacheCoverage(int Affected, int ConfirmedFree)
    {
        internal bool HasBothGroups => Affected >= MinimumHeadacheGroup && ConfirmedFree >= MinimumHeadacheGroup;
    }

    record CorrelationAxis(
        string? Recovery = null, Guid? Source = null, string? Dataset = null, string? Metric = null, string? Unit = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JournalCorrelationAxis? Journal = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Headache = false)
    {
        internal void Validate()
        {
            bool hasSource = Source != null || Dataset != null || Metric != null || Unit != null;
            if (Headache)
            {
                if (!hasSource && Recovery == null && Journal == null) return;
                throw new ArgumentException("A headache axis cannot also select another measurement.");
            }
            if (Journal != null && !hasSource && Recovery == null)
            {
                Journal.Validate();
                return;
            }
            if (Journal == null && Recovery != null && RecoveryDay.Units.ContainsKey(Recovery) && !hasSource) return;
            if (Journal == null && Recovery == null && Source.HasValue && Source != Guid.Empty
                && !string.IsNullOrWhiteSpace(Dataset) && !string.IsNullOrWhiteSpace(Metric) && Unit != null) return;
            throw new ArgumentException("Select one recovery metric, source series, journal field or headache axis.");
        }
    }

    record CorrelationSelection(CorrelationAxis X, CorrelationAxis Y, DateOnly End, int Days, int Lag);
    record SeriesCorrelationSummary(CorrelationAxis X, CorrelationAxis Y, DateOnly From, DateOnly End, int Lag,
        string Zone, string Method, int N, int Missing, double? Rho, Interval? Interval,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HeadacheCoverage? HeadacheX = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HeadacheCoverage? HeadacheY = null);
    record SeriesCorrelationReport(SeriesCorrelationSummary Summary, Pair[] Points);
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
            ValidateRange(input.Days, input.Lag);
            var from = input.End.AddDays(1 - input.Days);
            var values = await LoadAxes(db, [input.X, input.Y], from, input.End, zone, ct);
            var left = values[input.X];
            var right = values[input.Y];
            var pairs = Match(input.Days, from, i => left[i], i => right[i], input.Lag);
            var headacheX = input.X.Headache ? HeadacheGroups(pairs, left: true) : null;
            var headacheY = input.Y.Headache ? HeadacheGroups(pairs, left: false) : null;
            var rho = Coefficient(pairs, headacheX, headacheY);
            var missing = input.Days - input.Lag - pairs.Length;
            var interval = rho.HasValue && missing == 0 && headacheX == null && headacheY == null ? Bootstrap(pairs) : null;
            return Results.Ok(new SeriesCorrelationReport(new(input.X, input.Y, from, input.End, input.Lag, zone.Id,
                MethodFor([input.X, input.Y]), pairs.Length, missing, rho, interval, headacheX, headacheY), pairs));
        }).Produces<SeriesCorrelationReport>().Produces(400);
        api.MapPost("/analyses/series-correlation-matrix", async (
            SeriesMatrixSelection input, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
        {
            if (input.Axes == null || input.Axes.Length is < 2 or > MaximumAxes
                || input.Axes.Any(axis => axis == null) || input.Axes.Distinct().Count() != input.Axes.Length)
                throw new ArgumentException("Select two to six distinct correlation metrics.");

            ValidateRange(input.Days, input.Lag);
            foreach (var axis in input.Axes) axis.Validate();
            var from = input.End.AddDays(1 - input.Days);
            var values = await LoadAxes(db, input.Axes, from, input.End, zone, ct);
            var cells = new List<MatrixCell>(input.Axes.Length * input.Axes.Length);
            for (var row = 0; row < input.Axes.Length; row++)
            for (var column = 0; column < input.Axes.Length; column++)
            {
                var left = values[input.Axes[row]];
                var right = values[input.Axes[column]];
                var pairs = Match(input.Days, from, i => left[i], i => right[i], input.Lag);
                var headacheX = input.Axes[row].Headache ? HeadacheGroups(pairs, left: true) : null;
                var headacheY = input.Axes[column].Headache ? HeadacheGroups(pairs, left: false) : null;
                cells.Add(new(row, column, pairs.Length, input.Days - input.Lag - pairs.Length, Coefficient(pairs, headacheX, headacheY)));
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

    static async Task<Dictionary<CorrelationAxis, double?[]>> LoadAxes(
        NpgsqlDataSource db, CorrelationAxis[] axes, DateOnly from, DateOnly end, TimeZoneInfo zone, CancellationToken ct)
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
            if (axis.Headache)
            {
                var symptomatic = await JournalStudyOutcomes.SymptomaticHeadacheDays(connection, tx, from, end, zone, ct);
                var days = await connection.QueryAsync<double?>(new CommandDefinition(
                    "SELECT value / 100 FROM (" + JournalStudyOutcomes.HeadacheQuery + ") d ORDER BY day",
                    new { from, to = end, zone = zone.Id, symptomatic }, tx, cancellationToken: ct));
                values.Add(axis, days.ToArray());
                continue;
            }
            var medians = await connection.QueryAsync<double?>(new CommandDefinition(
                "SELECT median FROM (" + DailySeries.Query + ") d ORDER BY day",
                new { axis.Source, axis.Metric, axis.Dataset, axis.Unit, from, to = end }, tx, cancellationToken: ct));
            values.Add(axis, medians.ToArray());
        }
        await tx.CommitAsync(ct);
        return values;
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

    static string MethodFor(CorrelationAxis[] axes) => axes.Any(axis => axis.Headache) ? HeadacheMethod
        : axes.Any(axis => axis.Journal != null) ? JournalMethod : SeriesMethod;

    static HeadacheCoverage HeadacheGroups(Pair[] pairs, bool left)
    {
        var affected = pairs.Count(pair => (left ? pair.X : pair.Y) == 1);
        return new(affected, pairs.Length - affected);
    }

    static double? Coefficient(Pair[] pairs, HeadacheCoverage? headacheX = null, HeadacheCoverage? headacheY = null) =>
        pairs.Length >= MinimumPairs && headacheX?.HasBothGroups != false && headacheY?.HasBothGroups != false
            ? Statistics.Spearman(pairs.Select(p => (p.X, p.Y)).ToArray()) : null;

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
