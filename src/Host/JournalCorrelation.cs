using System.Globalization;
using Dapper;
using Npgsql;

namespace Life;

record JournalCorrelationAxis(string Type, int Version, string Field, string Operation)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Type) || Type.Length > 50 || Version < 1
            || string.IsNullOrWhiteSpace(Field) || Field.Length > 50
            || Operation is not ("median" or "sum" or "confirmed-sum"))
            throw new ArgumentException("Select a journal type version, numeric field and daily aggregation.");
        if (Operation == "confirmed-sum" && (Type, Field) is not
            (("coffee", "cups") or ("tea", "cups") or ("water", "ml") or ("caffeine", "mg") or ("alcohol", "glasses")))
            throw new ArgumentException("Confirmed totals are available for beverage quantities.");
    }
}

static class JournalCorrelation
{
    internal sealed record DailyReadings(double?[] Values, string Unit);

    internal static async Task<(Field Field, int[] Versions)> SelectField(
        NpgsqlConnection connection, NpgsqlTransaction snapshot, JournalCorrelationAxis axis, CancellationToken ct)
    {
        var definitions = await JournalFieldVersions.Load(connection, snapshot, axis.Type, ct);
        var selected = definitions.GetValueOrDefault(axis.Version)?.FirstOrDefault(f => f.Key == axis.Field);
        if (selected == null || (selected.Kind != "number" && (selected.Kind != "scale" || axis.Operation != "median")))
            throw new ArgumentException("Select a numeric field on this journal type version. Ratings use a median.");

        var versions = definitions.Where(pair => pair.Value.Any(f => JournalFieldVersions.SameIdentity(f, selected)
            && (f.Kind != "scale" || (f.Min == selected.Min && f.Max == selected.Max))))
            .Select(pair => pair.Key).ToArray();
        return (selected, versions);
    }

    internal static async Task<DailyReadings> Read(
        NpgsqlConnection connection, NpgsqlTransaction snapshot, JournalCorrelationAxis axis,
        DateOnly from, DateOnly to, TimeZoneInfo zone, CancellationToken ct)
    {
        var (selected, versions) = await SelectField(connection, snapshot, axis, ct);
        var totals = await connection.QueryAsync<string?>(new CommandDefinition("""
            WITH calendar AS (
                SELECT @from::date+i AS day FROM generate_series(0,@to::date-@from::date) i
            ), readings AS (
                SELECT (observed_at AT TIME ZONE @zone)::date AS day,
                    CASE WHEN type_version=ANY(@versions) AND jsonb_typeof(values_json->@field)='number'
                        THEN (values_json->>@field)::numeric END AS amount
                FROM entries WHERE NOT deleted AND type=@type
                    AND observed_at>=((@from::date-1)::timestamp AT TIME ZONE 'UTC')
                    AND observed_at<((@to::date+2)::timestamp AT TIME ZONE 'UTC')
            ), ordered AS (
                SELECT day,amount,row_number() OVER (PARTITION BY day ORDER BY amount NULLS LAST) AS position,
                    count(amount) OVER (PARTITION BY day) AS reported
                FROM readings WHERE day BETWEEN @from AND @to
            ), daily AS (
                SELECT day,
                    CASE WHEN @median THEN avg(amount) FILTER (WHERE position IN ((reported+1)/2,(reported+2)/2))
                        WHEN count(*)=count(amount) THEN sum(amount) END AS value
                FROM ordered GROUP BY day
            )
            SELECT (CASE WHEN NOT @confirmed THEN daily.value
                WHEN EXISTS (SELECT FROM entries e WHERE NOT e.deleted AND e.type='complete' AND e.zone=@zone
                    AND e.values_json->>'day'=to_char(calendar.day,'YYYY-MM-DD'))
                    THEN CASE WHEN daily.day IS NULL THEN 0 ELSE daily.value END END)::text
            FROM calendar LEFT JOIN daily USING(day) ORDER BY calendar.day
            """, new { axis.Type, axis.Field, from, to, zone = zone.Id, versions,
                median = axis.Operation == "median", confirmed = axis.Operation == "confirmed-sum" },
            snapshot, cancellationToken: ct));
        var unit = selected.Kind == "scale" && string.IsNullOrEmpty(selected.Unit) ? "score" : selected.Unit ?? "";
        return new(totals.Select(value => double.TryParse(value, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)
            ? (double?)n : null).ToArray(), unit);
    }
}
