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
