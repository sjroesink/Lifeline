using System.Data;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;

namespace Life;

internal sealed record HomeComparisonRequest([property: JsonRequired] DateOnly Day);
[JsonNumberHandling(JsonNumberHandling.Strict)]
internal sealed record HomeComparisonReading(double? Value, string? State, string Unit);
internal sealed record HomeComparisonSample(DateTime At, string Metric, string Status, HomeComparisonReading? Retained,
    HomeComparisonReading? FromSource);
internal sealed record HomeComparisonBatch(string Status, int Retained, int? FromSource, int? Matching,
    int? Different, int? OnlyRetained, int? OnlySource, int? Ambiguous, IReadOnlyList<HomeComparisonSample> Samples);
internal sealed record HomeComparisonReport(DateOnly Day, string Zone, DateTime CheckedAt, bool Excluded,
    HomeComparisonBatch? History = null, HomeComparisonBatch? Recorder = null);

internal static class HomeComparison
{
    const int SampleLimit = 12;

    sealed record Scope(SourceRow Source, HomeEntityPeriod[] Periods, bool Excluded)
    {
        internal bool SameMapping(Scope other) =>
            Identity(Source) == Identity(other.Source) && Periods.SequenceEqual(other.Periods);

        static (string BaseUrl, string Secret, string Entity, string? Attribute, string? UnitAttribute, string? FixedUnit)
            Identity(SourceRow source) =>
                (source.BaseUrl, source.Secret, source.Entity, source.Attribute, source.UnitAttribute, source.FixedUnit);
    }

    sealed record Stored(string Dataset, string Metric, DateTime At, double? Value, string? State, string Unit)
    {
        internal Point Point => new(Metric, At, Value, State, Unit);
    }

    internal static async Task<IResult> Run(Guid id, HomeComparisonRequest input, NpgsqlDataSource db, SourceReader reader,
        TimeZoneInfo zone, CancellationToken ct)
    {
        var day = input.Day;
        var checkedAt = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(checkedAt, zone));
        if (day.Year < 1990 || day > today) throw new ArgumentException("Select a past or current local date.");

        Scope? source;
        await using (var connection = await db.OpenConnectionAsync(ct))
        await using (var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
        {
            await connection.ExecuteAsync("SET TRANSACTION READ ONLY", transaction: tx);
            source = await ReadScope(id, day, connection, tx, ct);
            await tx.CommitAsync(ct);
        }
        if (source == null) return Results.NotFound();
        if (source.Excluded) return Results.Ok(new HomeComparisonReport(day, zone.Id, checkedAt, true));

        var start = Database.Midnight(day, zone);
        var end = day == today ? checkedAt : Database.Midnight(day.AddDays(1), zone);
        var (history, recorder) = await reader.CompareHome(source.Source, start, end, source.Periods, ct);

        // A privacy erasure or entity remapping may have completed while Home Assistant was responding.
        await using var saved = await db.OpenConnectionAsync(ct);
        await using var snapshot = await saved.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await saved.ExecuteAsync("SET TRANSACTION READ ONLY", transaction: snapshot);
        var current = await ReadScope(id, day, saved, snapshot, ct);
        if (current == null) return Results.NotFound();
        if (current.Excluded) return Results.Ok(new HomeComparisonReport(day, zone.Id, checkedAt, true));
        if (!source.SameMapping(current)) return Results.Conflict();
        var retained = (await saved.QueryAsync<Stored>(new CommandDefinition("""
            SELECT dataset,metric,observed_at AS At,value,state,unit FROM points
            WHERE source_id=@id AND day=@day AND observed_at>=@start AND observed_at<@end
            AND ((dataset='history' AND metric='environment') OR (dataset='hourly' AND metric IN
                ('environment.hour.mean','environment.hour.min','environment.hour.max','environment.hour.sum') AND value IS NOT NULL))
            """, new { id, day, start, end }, snapshot, cancellationToken: ct))).ToLookup(row => row.Dataset, row => row.Point);
        await snapshot.CommitAsync(ct);
        return Results.Ok(new HomeComparisonReport(day, zone.Id, checkedAt, false,
            Compare(retained["history"], history), Compare(retained["hourly"], recorder)));
    }

    static async Task<Scope?> ReadScope(Guid id, DateOnly day, NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct)
    {
        var source = await connection.QuerySingleOrDefaultAsync<SourceRow>(new CommandDefinition($"""
            SELECT s.id,s.kind,s.base_url AS BaseUrl,{HomeAccount.EffectiveSecret} AS secret,s.entity,s.interval_minutes AS IntervalMinutes,s.failures,
                h.attribute_name AS Attribute,h.unit_attribute AS UnitAttribute,h.fixed_unit AS FixedUnit
            FROM sources s LEFT JOIN home_attributes h ON s.id=h.source_id WHERE s.id=@id AND s.kind='ha'
            """, new { id }, tx, cancellationToken: ct));
        if (source == null) return null;
        var excluded = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT FROM excluded_days WHERE source_id=@id AND day=@day)",
            new { id, day }, tx, cancellationToken: ct));
        var periods = excluded ? [] : (await connection.QueryAsync<HomeEntityPeriod>(new CommandDefinition("""
            SELECT until_at AS Until,entity FROM home_entity_periods WHERE source_id=@id ORDER BY until_at
            """, new { id }, tx, cancellationToken: ct))).ToArray();
        return new(source, periods, excluded);
    }

    static HomeComparisonBatch Compare(IEnumerable<Point> retained, HomeProbeBatch probe)
    {
        var local = retained.ToDictionary(Key, Reading);
        var fresh = probe.Points.GroupBy(Key)
            .ToDictionary(group => group.Key, group => group.Select(Reading).Distinct().Take(2).ToArray());
        if (probe.Status is not ("available" or "empty"))
            return new(probe.Status, local.Count, probe.Status == "partial" ? fresh.Count : null,
                null, null, null, null, null, []);

        var counts = new Dictionary<string, int>();
        var differences = new List<HomeComparisonSample>();
        HomeComparisonSample? lastMatch = null;
        foreach (var key in local.Keys.Union(fresh.Keys).OrderByDescending(key => key.At).ThenBy(key => key.Metric, StringComparer.Ordinal))
        {
            local.TryGetValue(key, out var saved);
            fresh.TryGetValue(key, out var candidates);
            var incoming = candidates is { Length: 1 } ? candidates[0] : null;
            var status = candidates is { Length: > 1 } ? "ambiguous"
                : saved == null ? "onlySource" : incoming == null ? "onlyRetained" : saved == incoming ? "matching" : "different";
            counts[status] = counts.GetValueOrDefault(status) + 1;
            if (status == "matching") lastMatch ??= new(key.At, key.Metric, status, saved, incoming);
            else if (differences.Count < SampleLimit) differences.Add(new(key.At, key.Metric, status, saved, incoming));
        }
        if (lastMatch != null && differences.Count < SampleLimit) differences.Add(lastMatch);
        return new(probe.Status, local.Count, fresh.Count, counts.GetValueOrDefault("matching"), counts.GetValueOrDefault("different"),
            counts.GetValueOrDefault("onlyRetained"), counts.GetValueOrDefault("onlySource"), counts.GetValueOrDefault("ambiguous"), differences);
    }

    // PostgreSQL stores timestamps to microsecond precision.
    static (DateTime At, string Metric) Key(Point point) => (point.At.AddTicks(-(point.At.Ticks % 10)), point.Metric);
    static HomeComparisonReading Reading(Point point) => new(point.Value, point.Value == null ? point.State : null, point.Unit);
}
