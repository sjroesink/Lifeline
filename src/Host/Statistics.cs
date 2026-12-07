namespace Life;

static class Statistics
{
    public static void Map(RouteGroupBuilder api)
    {
        Correlations.Map(api);
        PeriodReports.Map(api);
        AnomalyReports.Map(api);
        api.MapGet("/analyses/baseline", RecoveryBaseline.ReadDay);
    }

    internal static double Median(double[] values)
    {
        Array.Sort(values);
        var lower = values[(values.Length - 1) / 2];
        var upper = values[values.Length / 2];
        var sum = lower + upper;
        return double.IsFinite(sum) ? sum / 2 : lower / 2 + upper / 2;
    }

    internal static double? Spearman((double X, double Y)[] pairs)
    {
        var x = CenteredRanks(pairs.Select(pair => pair.X));
        var y = CenteredRanks(pairs.Select(pair => pair.Y));
        return RankCorrelation(x, y, Dot(x, x), Dot(y, y));
    }

    internal static (double? Unadjusted, double? Adjusted) SpearmanWithControl((double X, double Y, double Control)[] rows)
    {
        var x = CenteredRanks(rows.Select(row => row.X));
        var y = CenteredRanks(rows.Select(row => row.Y));
        var control = CenteredRanks(rows.Select(row => row.Control));
        var xVariance = Dot(x, x);
        var yVariance = Dot(y, y);
        var controlVariance = Dot(control, control);
        var unadjusted = RankCorrelation(x, y, xVariance, yVariance);
        if (unadjusted == null || controlVariance == 0) return (unadjusted, null);

        // Centered ranks give a zero intercept. Remove the fitted rank from each observation.
        var xSlope = Dot(x, control) / controlVariance;
        var ySlope = Dot(y, control) / controlVariance;
        for (var index = 0; index < rows.Length; index++)
        {
            x[index] -= xSlope * control[index];
            y[index] -= ySlope * control[index];
        }

        var xResidualVariance = Dot(x, x);
        var yResidualVariance = Dot(y, y);
        // A rank perfectly explained by the control can leave rounding noise in its residuals.
        const double minimumRelativeVariance = 1e-12;
        return (unadjusted, xResidualVariance <= xVariance * minimumRelativeVariance ||
            yResidualVariance <= yVariance * minimumRelativeVariance
            ? null : RankCorrelation(x, y, xResidualVariance, yResidualVariance));
    }

    static double[] CenteredRanks(IEnumerable<double> values)
    {
        var ordered = values.Select((value, index) => (value, index)).OrderBy(v => v.value).ToArray();
        var ranks = new double[ordered.Length];
        var middle = (ordered.Length + 1) / 2.0;
        for (var i = 0; i < ordered.Length;)
        {
            var j = i + 1;
            while (j < ordered.Length && ordered[j].value == ordered[i].value) j++;
            var rank = (i + j + 1) / 2.0 - middle;
            for (var k = i; k < j; k++)
                ranks[ordered[k].index] = rank;
            i = j;
        }
        return ranks;
    }

    static double? RankCorrelation(double[] x, double[] y, double xVariance, double yVariance) =>
        xVariance == 0 || yVariance == 0 ? null : Math.Clamp(Dot(x, y) / Math.Sqrt(xVariance * yVariance), -1, 1);

    static double Dot(double[] left, double[] right)
    {
        double sum = 0;
        for (var index = 0; index < left.Length; index++)
            sum += left[index] * right[index];
        return sum;
    }
}
