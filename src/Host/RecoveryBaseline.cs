using Dapper;
using Npgsql;

namespace Life;

sealed class RecoveryBaseline
{
    internal const int Lookback = 28, MinimumReference = 14;
    internal sealed record Reading(DateOnly Day, Guid Source, string Label, double? Value);
    internal sealed record Reference(DateOnly Day, double Value);
    internal sealed record SourceOption(Guid Id, string Label);
    internal sealed record Estimate(Reference[] References, double? Median, double? Mad, double? RobustZ);
    internal sealed record BaselineReport(string Metric, DateOnly Day, int Count, double? Median, double? Mad,
        double? Value, double? RobustZ, string Method, string Unit, Guid? Source, SourceOption[] Sources, Reference[] References);

    readonly ILookup<DateOnly, Reading> byDay;
    internal SourceOption[] Sources { get; }

    internal RecoveryBaseline(Reading[] rows)
    {
        byDay = rows.ToLookup(r => r.Day);
        Sources = rows.Select(r => new SourceOption(r.Source, r.Label)).Distinct()
            .OrderBy(s => s.Label, StringComparer.Ordinal).ThenBy(s => s.Id).ToArray();
    }

    internal static async Task<RecoveryBaseline> Load(string metric, DateOnly start, DateOnly end,
        NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        return await Load(metric, start, end, connection, null, ct);
    }

    internal static async Task<RecoveryBaseline> Load(string metric, DateOnly start, DateOnly end,
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken ct)
    {
        if (!RecoveryDay.Units.ContainsKey(metric)) throw new ArgumentException("Select a known recovery metric.");
        var rows = await connection.QueryAsync<Reading>(new CommandDefinition("""
            WITH readings AS (
                SELECT day,source_id,CASE @metric WHEN 'sleep' THEN seconds ELSE score END AS v
                FROM effective_nights WHERE @metric IN ('sleep','score') AND day BETWEEN @start AND @end
                UNION ALL
                SELECT day,source_id,value FROM points WHERE day BETWEEN @start AND @end
                    AND ((@metric='rest' AND metric='heart.rest' AND unit='bpm') OR
                         (@metric='hrv' AND metric='hrv.night' AND unit='ms'))
            )
            SELECT r.day,r.source_id AS source,s.label,
                CASE WHEN count(*)=1 AND max(v) > '-Infinity'::float8 AND max(v) < 'Infinity'::float8
                    THEN max(v)::float8 END AS value
            FROM readings r JOIN sources s ON s.id=r.source_id
            WHERE NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=r.source_id AND x.day=r.day)
            GROUP BY r.day,r.source_id,s.label
            """, new { metric, start, end }, transaction, cancellationToken: ct));
        return new(rows.ToArray());
    }

    internal bool HasMultipleSources(DateOnly day) => byDay[day].Count() > 1;

    internal Reading? On(DateOnly day, Guid? selected)
    {
        var candidates = byDay[day];
        if (selected.HasValue) return candidates.SingleOrDefault(r => r.Source == selected);
        return candidates.Count() == 1 ? candidates.First() : null;
    }

    internal Guid? ReferenceSource(DateOnly day, Guid? selected)
    {
        if (selected.HasValue || byDay[day].Any()) return selected ?? On(day, null)?.Source;
        // A missing target day can still have an unambiguous historical baseline.
        var candidates = byDay.Where(g => g.Count() == 1 && g.First().Value.HasValue)
            .Select(g => g.First().Source).Distinct().Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    internal Estimate Compare(DateOnly day, Guid? source, Guid? selected, double? value)
    {
        var reference = new List<Reference>(Lookback);
        if (source.HasValue)
            for (int offset = Lookback; offset > 0; offset--)
            {
                var reading = On(day.AddDays(-offset), selected);
                if (reading?.Value is double previous && reading.Source == source)
                    reference.Add(new(reading.Day, previous));
            }
        var values = reference.ToArray();
        if (values.Length < MinimumReference) return new(values, null, null, null);
        var median = Statistics.Median(values.Select(r => r.Value).ToArray());
        var mad = Statistics.Median(values.Select(r => Math.Abs(r.Value - median)).ToArray());
        return new(values, median, mad, mad > 0 ? .67448975 * (value - median) / mad : null);
    }

    internal static async Task<BaselineReport> ReadDay(string metric, DateOnly day, Guid? source, NpgsqlDataSource db, CancellationToken ct)
    {
        if (day.Year < 1990) throw new ArgumentException("Select a day from 1990 onward.");
        var start = day.AddDays(-Lookback);
        var window = await Load(metric, start, day, db, ct);
        var current = window.On(day, source);
        var referenceSource = window.ReferenceSource(day, source);
        var baseline = window.Compare(day, referenceSource, source, current?.Value);
        return new(metric, day, baseline.References.Length, baseline.Median, baseline.Mad, current?.Value,
            baseline.RobustZ, "prior-28d-source-mad-v3", metric == "sleep" ? "s" : RecoveryDay.Units[metric],
            referenceSource, window.Sources, baseline.References);
    }
}
