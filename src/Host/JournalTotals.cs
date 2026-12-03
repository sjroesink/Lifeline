using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;

namespace Life;

[JsonNumberHandling(JsonNumberHandling.Strict)]
sealed record JournalTotal(long Entries, long DaysWithEntries, long Amounts, string? Total, long MissingChoice);

static class JournalTotals
{
    sealed record Definition(int Version, string Fields);

    internal static async Task<JournalTotal> Read(string type, int version, DateOnly from, DateOnly to,
        string? field, string? choice, string? value, string? fromClock, string? untilClock, bool? strictStart,
        NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        PeriodReports.ValidateRange(from, to);
        LocalClockWindow.Validate(fromClock, untilClock, strictStart);
        if ((choice == null) != (value == null))
            throw new ArgumentException("Choose both a choice field and its value.");
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var snapshot = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var definitions = (await connection.QueryAsync<Definition>(new CommandDefinition(
            "SELECT version,fields::text FROM entry_types WHERE key=@type", new { type }, snapshot, cancellationToken: ct)))
            .ToDictionary(row => row.Version, row => JsonSerializer.Deserialize<Field[]>(row.Fields, Database.Json)!);
        if (!definitions.TryGetValue(version, out var fields))
            throw new ArgumentException("Select an existing journal type and version.");
        var amountField = fields.FirstOrDefault(f => f.Key == field && f.Kind == "number");
        var choiceField = fields.FirstOrDefault(f => f.Key == choice && f.Kind == "choice" && f.Options?.Contains(value) == true);
        if ((field != null && amountField == null) || (choice != null && choiceField == null))
            throw new ArgumentException("Select a numeric field and a choice defined for this journal type version.");

        int[] CompatibleVersions(Field? selected) => definitions.Where(pair => selected != null
            && pair.Value.Any(f => f.Key == selected.Key && f.Kind == selected.Kind && f.Label == selected.Label
                && (f.Unit ?? "") == (selected.Unit ?? "") && (f.Kind != "choice" || f.Options?.Contains(value) == true)))
            .Select(pair => pair.Key).ToArray();
        var args = new { type, field, choice, value, amountVersions = CompatibleVersions(amountField),
            choiceVersions = CompatibleVersions(choiceField), from, to, zone = zone.Id, fromClock, untilClock, strict = strictStart == true };
        var result = await connection.QuerySingleAsync<JournalTotal>(new CommandDefinition($"""
            WITH selected AS (
                SELECT local.day, CASE WHEN @choice::text IS NULL THEN true
                    WHEN e.type_version=ANY(@choiceVersions) AND jsonb_typeof(e.values_json->@choice)='string'
                    THEN e.values_json->>@choice=@value END AS matches,
                    CASE WHEN e.type_version=ANY(@amountVersions) AND jsonb_typeof(e.values_json->@field)='number'
                        THEN (e.values_json->>@field)::numeric END AS amount
                FROM entries e CROSS JOIN LATERAL (SELECT (e.observed_at AT TIME ZONE @zone)::time AS clock,
                    (e.observed_at AT TIME ZONE @zone)::date AS day) local
                {LocalClockWindow.Bounds}
                -- Use the time index for the broad range, then test the actual calendar day.
                -- A local midnight itself can be skipped or repeated.
                WHERE NOT e.deleted AND e.type=@type
                    AND e.observed_at >= ((@from::date-1)::timestamp AT TIME ZONE 'UTC')
                    AND e.observed_at < ((@to::date+2)::timestamp AT TIME ZONE 'UTC')
                    AND local.day BETWEEN @from AND @to
                    AND {LocalClockWindow.Includes}
            )
            SELECT count(*) FILTER(WHERE matches) AS entries,count(DISTINCT day) FILTER(WHERE matches) AS daysWithEntries,
                count(amount) FILTER(WHERE matches) AS amounts,trim_scale(sum(amount) FILTER(WHERE matches))::text AS total,
                count(*) FILTER(WHERE matches IS NULL) AS missingChoice FROM selected
            """, args, snapshot, cancellationToken: ct));
        await snapshot.CommitAsync(ct);
        return result;
    }
}
