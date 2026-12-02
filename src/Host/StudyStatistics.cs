namespace Life;

static class StudyStatistics
{
    internal static double[]? BlockInterval(IReadOnlyList<StudyPoint> points)
    {
        // Use complete calendar weeks within each arm. Windows never cross gaps or washout.
        var represented = new HashSet<DateOnly>();
        var a = new List<double[]>();
        var b = new List<double[]>();
        for (int i = 0; i + 7 <= points.Count; i++)
        {
            var block = points.Skip(i).Take(7).ToArray();
            if (
                block[^1].Day.DayNumber - block[0].Day.DayNumber != 6
                || block.Any(p => p.Arm != block[0].Arm || p.Washout || !p.Value.HasValue)
            )
                continue;
            (block[0].Arm == "A" ? a : b).Add(block.Select(p => p.Value!.Value).ToArray());
            foreach (var day in block)
                represented.Add(day.Day);
        }
        var na = points.Count(p => p.Arm == "A" && !p.Washout);
        var nb = points.Count(p => p.Arm == "B" && !p.Washout);
        if (
            na < 28
            || nb < 28
            || a.Count < 4
            || b.Count < 4
            || represented.Count != na + nb
            || points.Any(p => !p.Washout && !p.Value.HasValue)
        )
            return null;
        var rng = new Random(1381);
        var samples = new double[1000];
        double Mean(List<double[]> blocks, int count)
        {
            double sum = 0;
            int remaining = count;
            while (remaining > 0)
            {
                var block = blocks[rng.Next(blocks.Count)];
                var take = Math.Min(remaining, 7);
                for (int i = 0; i < take; i++)
                    sum += block[i];
                remaining -= take;
            }
            return sum / count;
        }
        for (int i = 0; i < samples.Length; i++)
            samples[i] = Mean(b, nb) - Mean(a, na);
        Array.Sort(samples);
        return [samples[24], samples[974]];
    }
}
