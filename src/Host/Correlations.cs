using System.Data;
using Dapper;
using Npgsql;

namespace Life;

static class Correlations
{
    internal const int MaximumLag = 7;
    const string Method = "spearman-calendar-v2";

    record Pair(DateOnly XDay, DateOnly YDay, double X, double Y);

    record Cell(string X, string Y, int N, int Missing, double? Rho);

    record Interval(double Lower, double Upper, int BlockDays, int Replicates);
    record CorrelationAxis(string? Recovery = null, Guid? Source = null, string? Dataset = null, string? Metric = null, string? Unit = null)
    {
        internal void Validate()
        {
            if (Recovery != null && RecoveryDay.Units.ContainsKey(Recovery)
                && Source == null && Dataset == null && Metric == null && Unit == null) return;
            if (Recovery == null && Source.HasValue && Source != Guid.Empty
                && !string.IsNullOrWhiteSpace(Dataset) && !string.IsNullOrWhiteSpace(Metric) && Unit != null) return;
            throw new ArgumentException("Select a recovery metric or a series with its source, dataset, metric and unit.");
        }
    }

    record CorrelationSelection(CorrelationAxis X, CorrelationAxis Y, DateOnly End, int Days, int Lag);
    record SeriesCorrelationSummary(CorrelationAxis X, CorrelationAxis Y, DateOnly From, DateOnly End, int Lag,
        string Zone, string Method, int N, int Missing, double? Rho, Interval? Interval);
    record SeriesCorrelationReport(SeriesCorrelationSummary Summary, Pair[] Points);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/analyses/series-correlation", async (CorrelationSelection input, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct) =>
        {
            if (input.X == null || input.Y == null) throw new ArgumentException("Select both axes.");
            input.X.Validate();
            input.Y.Validate();
            ValidateRange(input.Days, input.Lag);
            var from = input.End.AddDays(1 - input.Days);
            await using var connection = await db.OpenConnectionAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var recovery = input.X.Recovery != null || input.Y.Recovery != null
                ? await RecoveryDay.Load(connection, from, input.End, tx) : [];
            async Task<double?[]> Read(CorrelationAxis axis)
            {
                if (axis.Recovery != null) return recovery.Select(day => day.Value(axis.Recovery)).ToArray();
                return (await connection.QueryAsync<double?>(new CommandDefinition(
                    "SELECT median FROM (" + DailySeries.Query + ") d ORDER BY day",
                    new { axis.Source, axis.Metric, axis.Dataset, axis.Unit, from, to = input.End },
                    tx, cancellationToken: ct))).ToArray();
            }
            var left = await Read(input.X);
            var right = input.X == input.Y ? left : await Read(input.Y);
            await tx.CommitAsync(ct);
            var pairs = Match(input.Days, from, i => left[i], i => right[i], input.Lag);
            var cell = Summarize("x", "y", pairs, input.Days - input.Lag);
            var interval = cell.Rho.HasValue && cell.Missing == 0 ? Bootstrap(pairs) : null;
            return Results.Ok(new SeriesCorrelationReport(new(input.X, input.Y, from, input.End, input.Lag, zone.Id,
                "spearman-series-day-median-v1", cell.N, cell.Missing, cell.Rho, interval), pairs));
        }).Produces<SeriesCorrelationReport>().Produces(400);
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

    static void ValidateRange(int days, int lag)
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
            pairs.Length >= 5 ? Statistics.Spearman(pairs.Select(p => (p.X, p.Y)).ToArray()) : null
        );

    static Interval? Bootstrap(Pair[] pairs)
    {
        const int block = 7,
            repeats = 1000;
        if (pairs.Length < 4 * block)
            return null;
        var random = new Random(137);
        var sample = new (double X, double Y)[pairs.Length];
        var estimates = new List<double>(repeats);
        for (var i = 0; i < repeats; i++)
        {
            for (var offset = 0; offset < sample.Length; offset += block)
            {
                var start = random.Next(pairs.Length - block + 1);
                for (var j = 0; j < Math.Min(block, sample.Length - offset); j++)
                {
                    var pair = pairs[start + j];
                    sample[offset + j] = (pair.X, pair.Y);
                }
            }
            if (Statistics.Spearman(sample) is double rho)
                estimates.Add(rho);
        }
        if (estimates.Count < 950)
            return null;
        estimates.Sort();
        return new Interval(
            estimates[(int)Math.Ceiling(estimates.Count * .025) - 1],
            estimates[(int)Math.Ceiling(estimates.Count * .975) - 1],
            block,
            estimates.Count
        );
    }
}
