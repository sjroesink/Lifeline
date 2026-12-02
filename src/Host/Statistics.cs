using Dapper;
using Npgsql;

namespace Life;

static class Statistics
{
    static readonly Dictionary<string, string> Columns = new()
    {
        ["sleep"] = "seconds",
        ["hrv"] = "hrv",
        ["rest"] = "\"restingHeart\"",
        ["score"] = "score",
    };

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet(
            "/analyses/correlation",
            async (
                string x,
                string y,
                int lag,
                DateOnly end,
                int days,
                NpgsqlDataSource db,
                TimeZoneInfo zone
            ) =>
            {
                if (
                    lag is < 0 or > 7
                    || days is < 7 or > 366
                    || !Columns.TryGetValue(x, out var left)
                    || !Columns.TryGetValue(y, out var right)
                )
                    throw new ArgumentException(
                        "Select two known metrics and a lag between 0 and 7 days."
                    );
                var query =
                    "WITH days AS ("
                    + Analysis.Daily
                    + ") SELECT a."
                    + left
                    + "::float8 AS X,b."
                    + right
                    + "::float8 AS Y FROM days a JOIN days b ON b.day=a.day+@lag WHERE a."
                    + left
                    + " IS NOT NULL AND b."
                    + right
                    + " IS NOT NULL ORDER BY a.day";
                await using var c = await db.OpenConnectionAsync();
                var pairs = (
                    await c.QueryAsync<(double X, double Y)>(
                        query,
                        Analysis.Parameters(
                            new
                            {
                                from = end.AddDays(1 - days),
                                to = end,
                                zone = zone.Id,
                                lag,
                            }
                        )
                    )
                ).ToArray();
                return Results.Ok(
                    new
                    {
                        x,
                        y,
                        lag,
                        n = pairs.Length,
                        missing = days - lag - pairs.Length,
                        rho = pairs.Length >= 5 ? Spearman(pairs) : null,
                        method = "spearman-paired-v1",
                    }
                );
            }
        );
        api.MapGet(
            "/analyses/baseline",
            async (string metric, DateOnly day, NpgsqlDataSource db, TimeZoneInfo zone) =>
            {
                if (!Columns.TryGetValue(metric, out var field))
                    throw new ArgumentException("Unknown metric.");
                await using var c = await db.OpenConnectionAsync();
                var values = (
                    await c.QueryAsync<double?>(
                        "SELECT " + field + "::float8 FROM (" + Analysis.Daily + ") d ORDER BY day",
                        Analysis.Parameters(
                            new
                            {
                                from = day.AddDays(-28),
                                to = day,
                                zone = zone.Id,
                            }
                        )
                    )
                ).ToArray();
                var previous = values.SkipLast(1).OfType<double>().ToArray();
                double? median = null,
                    mad = null,
                    z = null;
                if (previous.Length >= 14)
                {
                    median = Median(previous);
                    mad = Median(previous.Select(v => Math.Abs(v - median.Value)).ToArray());
                    if (mad > 0 && values[^1] is double now)
                        z = .67448975 * (now - median) / mad;
                }
                return Results.Ok(
                    new
                    {
                        metric,
                        day,
                        count = previous.Length,
                        median,
                        mad,
                        value = values[^1],
                        robustZ = z,
                        method = "prior-28d-mad-v1",
                    }
                );
            }
        );
    }

    internal static double Median(double[] values)
    {
        Array.Sort(values);
        return (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;
    }

    internal static double? Spearman((double X, double Y)[] pairs)
    {
        double[] Ranks(IEnumerable<double> values)
        {
            var ordered = values
                .Select((value, index) => (value, index))
                .OrderBy(v => v.value)
                .ToArray();
            var ranks = new double[ordered.Length];
            for (int i = 0; i < ordered.Length; )
            {
                int j = i + 1;
                while (j < ordered.Length && ordered[j].value == ordered[i].value)
                    j++;
                for (int k = i; k < j; k++)
                    ranks[ordered[k].index] = (i + j + 1) / 2.0;
                i = j;
            }
            return ranks;
        }
        var a = Ranks(pairs.Select(p => p.X));
        var b = Ranks(pairs.Select(p => p.Y));
        double middle = (a.Length + 1) / 2.0,
            cross = 0,
            xx = 0,
            yy = 0;
        for (int i = 0; i < a.Length; i++)
        {
            var dx = a[i] - middle;
            var dy = b[i] - middle;
            cross += dx * dy;
            xx += dx * dx;
            yy += dy * dy;
        }
        return xx == 0 || yy == 0 ? null : cross / Math.Sqrt(xx * yy);
    }
}
