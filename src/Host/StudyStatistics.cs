namespace Life;

record StudyContrast(StudySummary Baseline, StudySummary Intervention, double? Difference);
record StudyCycle(int Number, string Status, ExperimentPhase First, ExperimentPhase Second,
    StudyContrast All, StudyContrast CheckIns, StudyContrast? Journal);
record StudyCycleSummary(int Comparable, double? Difference, double? Minimum, double? Maximum);
record StudyCycleReport(string Method, int MinimumDaysPerPhase, int MinimumCycles,
    StudyCycle[] Cycles, StudyCycleSummary All, StudyCycleSummary CheckIns, StudyCycleSummary? Journal);

static class StudyStatistics
{
    const int MinimumDaysPerPhase = 5;
    const int MinimumCycles = 2;

    internal static StudySummary Summarize(IEnumerable<StudyPoint> points, string arm, DateOnly today,
        Func<StudyPoint, bool>? keep = null)
    {
        var all = points.Where(point => point.Arm == arm).ToArray();
        var kept = all.Where(point => point.Day <= today && !point.Washout && (keep == null || keep(point))).ToArray();
        return new(all.Length, all.Count(point => point.Day > today), kept.Count(point => point.Value.HasValue),
            kept.Count(point => point.Value == null), all.Count(point => point.Washout),
            kept.Count(point => point.Adherence == "met"), kept.Count(point => point.Adherence != "unknown"),
            kept.Average(point => point.Value));
    }

    internal static double? Difference(StudySummary baseline, StudySummary intervention) =>
        baseline.Available >= MinimumDaysPerPhase && intervention.Available >= MinimumDaysPerPhase
            ? intervention.Mean - baseline.Mean : null;

    internal static StudyCycleReport? CompareCycles(ExperimentPhase[] phases, IReadOnlyList<StudyPoint> points,
        DateOnly today, Func<StudyPoint, bool> includeCheckIn, Func<StudyPoint, bool>? includeJournal)
    {
        if (phases.Length <= 2 || phases.Length % 2 != 0) return null;

        var cycles = phases.Chunk(2).Select((pair, index) =>
        {
            var first = pair[0];
            var second = pair[1];
            var cyclePoints = points.Where(point => point.Day >= first.Start && point.Day <= second.End).ToArray();
            var status = second.End < today ? "complete" : first.Start > today ? "scheduled" : "ongoing";
            StudyContrast Contrast(Func<StudyPoint, bool>? keep = null)
            {
                var a = Summarize(cyclePoints, "A", today, keep);
                var b = Summarize(cyclePoints, "B", today, keep);
                return new(a, b, status == "complete" ? Difference(a, b) : null);
            }
            return new StudyCycle(index + 1, status, first, second, Contrast(), Contrast(includeCheckIn),
                includeJournal == null ? null : Contrast(includeJournal));
        }).ToArray();

        StudyCycleSummary Average(Func<StudyCycle, StudyContrast?> select)
        {
            var differences = cycles.Select(cycle => select(cycle)?.Difference)
                .Where(difference => difference.HasValue).Select(difference => difference.GetValueOrDefault()).ToArray();
            return differences.Length < MinimumCycles ? new(differences.Length, null, null, null)
                : new(differences.Length, differences.Average(), differences.Min(), differences.Max());
        }

        return new("cycle-mean-equal-weight-v1", MinimumDaysPerPhase, MinimumCycles, cycles,
            Average(cycle => cycle.All), Average(cycle => cycle.CheckIns),
            includeJournal == null ? null : Average(cycle => cycle.Journal));
    }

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
