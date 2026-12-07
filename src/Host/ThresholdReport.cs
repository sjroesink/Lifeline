using System.Data;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace Life;

internal sealed record ThresholdSeries(Guid Source, string Dataset, string Metric, string Unit);
internal sealed record ThresholdJournal(string Type, int Version, string Field);
internal sealed record ThresholdRequest(DateOnly From, DateOnly To, string Direction, string Limit, string Aggregation,
    ThresholdSeries? Series = null, ThresholdJournal? Journal = null, string? FromClock = null,
    string? UntilClock = null, bool? StrictStart = null);
internal sealed record ThresholdDay(DateOnly Day, string Status, string? Value, long Records, long Numeric);
internal sealed record ThresholdResult(DateOnly From, DateOnly To, string Zone, string Unit, int MatchingDays, int OtherDays,
    int MissingDays, int ExcludedDays, IReadOnlyList<ThresholdDay> Days);

internal static partial class ThresholdReport
{
    [GeneratedRegex(@"\A-?[0-9]{1,32}(?:\.[0-9]{1,16})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    internal static async Task<IResult> Read(ThresholdRequest request, NpgsqlDataSource db, TimeZoneInfo zone,
        CancellationToken ct)
    {
        PeriodReports.ValidateRange(request.From, request.To);
        LocalClockWindow.Validate(request.FromClock, request.UntilClock, request.StrictStart);
        if ((request.Series == null) == (request.Journal == null) || request.Limit is not { Length: > 0 and <= 50 }
            || !NumberPattern().IsMatch(request.Limit))
            throw new ArgumentException("Choose one reading and a numeric threshold.");

        var comparison = request.Direction switch
        {
            "above" => ">", "atOrAbove" => ">=", "below" => "<", "atOrBelow" => "<=",
            _ => throw new ArgumentException("Choose a supported threshold direction."),
        };
        // Only these fixed expressions can be interpolated into the query. User values stay parameters.
        var calculation = request.Aggregation switch
        {
            "any" when request.Direction is "above" or "atOrAbove" => "max(value)",
            "any" or "minimum" => "min(value)",
            "maximum" => "max(value)",
            "mean" => "avg(value)",
            "median" => "avg(value) FILTER (WHERE position IN ((numeric_count+1)/2,(numeric_count+2)/2))",
            "sum" when request.Journal != null => "CASE WHEN count(*)=count(value) THEN sum(value) END",
            _ => throw new ArgumentException("Choose a supported daily calculation for the selected reading."),
        };
        var hasClock = request.FromClock != null || request.UntilClock != null;
        var series = request.Series;
        string unit;
        var arguments = new DynamicParameters(new
        {
            request.From, request.To, request.Limit, request.FromClock, request.UntilClock,
            strict = request.StrictStart == true, hasClock, zone = zone.Id, source = series?.Source,
        });
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var snapshot = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        string select;
        if (series != null)
        {
            if (series.Source == Guid.Empty || string.IsNullOrWhiteSpace(series.Dataset)
                || string.IsNullOrWhiteSpace(series.Metric) || series.Unit == null)
                throw new ArgumentException("Choose an exact source, dataset, measurement and unit.");
            unit = series.Unit;
            arguments.AddDynamicParams(new { series.Dataset, series.Metric, unit });
            var timed = await connection.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition($"""
                SELECT {SeriesPatterns.TimedSeries} FROM sources
                WHERE id=@source AND EXISTS(SELECT FROM points p WHERE p.source_id=@source
                    AND p.dataset=@dataset AND p.metric=@metric AND p.unit=@unit)
                """, arguments, snapshot, cancellationToken: ct));
            if (timed == null) return Results.NotFound();
            if (hasClock && !timed.Value)
                throw new ArgumentException("Choose a series with observation times for a clock window.");
            select = $"""
                SELECT p.day,CASE WHEN p.value > '-Infinity'::float8 AND p.value < 'Infinity'::float8
                    THEN p.value::text::numeric END AS value
                FROM points p JOIN calendar c ON c.day=p.day AND NOT c.excluded
                CROSS JOIN LATERAL (SELECT (p.observed_at AT TIME ZONE @zone)::time AS clock,
                    (p.observed_at AT TIME ZONE @zone)::date AS day) local
                {LocalClockWindow.Bounds}
                WHERE p.source_id=@source AND p.dataset=@dataset AND p.metric=@metric AND p.unit=@unit
                    AND p.day BETWEEN @from AND @to AND (NOT @hasClock OR local.day=p.day)
                    AND {LocalClockWindow.Includes}
                """;
        }
        else
        {
            var journal = request.Journal!;
            var axis = new JournalCorrelationAxis(journal.Type, journal.Version, journal.Field, "median");
            axis.Validate();
            var (field, versions) = await JournalCorrelation.SelectField(connection, snapshot, axis, ct);
            if (request.Aggregation == "sum" && field.Kind != "number")
                throw new ArgumentException("Choose a numeric amount for a journal total.");
            unit = field.Kind == "scale" && string.IsNullOrEmpty(field.Unit) ? "score" : field.Unit ?? "";
            arguments.AddDynamicParams(new { journal.Type, journal.Field, versions });
            select = $"""
                SELECT local.day,CASE WHEN e.type_version=ANY(@versions) AND jsonb_typeof(e.values_json->@field)='number'
                    THEN (e.values_json->>@field)::numeric END AS value
                FROM entries e
                CROSS JOIN LATERAL (SELECT (e.observed_at AT TIME ZONE @zone)::time AS clock,
                    (e.observed_at AT TIME ZONE @zone)::date AS day) local
                {LocalClockWindow.Bounds}
                WHERE NOT e.deleted AND e.type=@type
                    AND e.observed_at>=((@from::date-1)::timestamp AT TIME ZONE 'UTC')
                    AND e.observed_at<((@to::date+2)::timestamp AT TIME ZONE 'UTC')
                    AND local.day BETWEEN @from AND @to AND {LocalClockWindow.Includes}
                """;
        }
        var dailyReadings = request.Aggregation == "median"
            ? """
              SELECT day,value,row_number() OVER (PARTITION BY day ORDER BY value NULLS LAST) AS position,
                  count(value) OVER (PARTITION BY day) AS numeric_count FROM readings
              """
            : "SELECT day,value FROM readings";
        var rows = (await connection.QueryAsync<ThresholdDay>(new CommandDefinition($"""
            WITH calendar AS (
                SELECT @from::date+i AS day, x.day IS NOT NULL AS excluded
                FROM generate_series(0,@to::date-@from::date) i
                LEFT JOIN excluded_days x ON x.source_id=@source AND x.day=@from::date+i
            ), readings AS ({select}), prepared AS ({dailyReadings}), daily AS (
                SELECT day,count(*) AS records,count(value) AS numeric,{calculation} AS compared
                FROM prepared GROUP BY day
            )
            SELECT c.day,CASE WHEN c.excluded THEN 'excluded' WHEN d.compared IS NULL THEN 'missing'
                    WHEN d.compared {comparison} CAST(@limit AS numeric) THEN 'match' ELSE 'other' END AS status,
                trim_scale(d.compared)::text AS value,coalesce(d.records,0) AS records,coalesce(d.numeric,0) AS numeric
            FROM calendar c LEFT JOIN daily d ON d.day=c.day ORDER BY c.day
            """, arguments, snapshot, cancellationToken: ct))).AsList();
        await snapshot.CommitAsync(ct);
        return Results.Ok(new ThresholdResult(request.From, request.To, zone.Id, unit,
            rows.Count(day => day.Status == "match"), rows.Count(day => day.Status == "other"),
            rows.Count(day => day.Status == "missing"), rows.Count(day => day.Status == "excluded"), rows));
    }
}
