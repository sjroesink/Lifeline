using Dapper;
using Npgsql;

namespace Life;

static class JournalStudyOutcomes
{
    internal static readonly HashSet<string> Ratings =
    [
        "energy", "mood", "journal.concentration", "journal.stress", "journal.motivation",
        "journal.fatigue", "journal.pain", "journal.workload"
    ];

    internal const string RatingsQuery = """
        WITH ratings AS (
            SELECT (observed_at AT TIME ZONE @zone)::date AS day,
                CASE WHEN jsonb_typeof(values_json->'score')='number' THEN (values_json->>'score')::numeric END AS score
            FROM entries WHERE NOT deleted AND type=@outcome
                AND (type_version=1 OR (type IN ('energy','mood') AND type_version=2))
                AND observed_at>=@from::date::timestamp AT TIME ZONE @zone
                AND observed_at<(@to::date+1)::timestamp AT TIME ZONE @zone
        ), daily_scores AS (
            SELECT day,percentile_cont(.5) WITHIN GROUP (ORDER BY score) AS value
            FROM ratings WHERE score BETWEEN 1 AND 5 GROUP BY day
        )
        SELECT d.day,s.value FROM (SELECT @from::date+i AS day FROM generate_series(0,@to::date-@from::date) i) d
        LEFT JOIN daily_scores s USING(day)
        """;

    internal static readonly string HeadacheQuery = SymptomQuery(namedSymptom: false);

    internal static string SymptomQuery(bool namedSymptom) => $"""
        WITH confirmed AS (
            SELECT DISTINCT values_json->>'day' AS day FROM entries
            WHERE NOT deleted AND zone=@zone AND {(namedSymptom
                ? "type='journal.symptom_free' AND lower(btrim(values_json->>'name'))=lower(@symptom)"
                : "type='journal.headache_free'")}
                AND values_json->>'day' BETWEEN to_char(@from::date,'YYYY-MM-DD') AND to_char(@to::date,'YYYY-MM-DD')
        ), evidence AS (
            SELECT d.day,d.day=ANY(@symptomatic) AS affected,c.day IS NOT NULL AS confirmed_free
            FROM (SELECT @from::date+i AS day FROM generate_series(0,@to::date-@from::date) i) d
            LEFT JOIN confirmed c ON c.day=to_char(d.day,'YYYY-MM-DD')
        )
        SELECT day,CASE WHEN affected AND NOT confirmed_free THEN 100 WHEN confirmed_free AND NOT affected THEN 0 END AS value,
            affected AND confirmed_free AS conflicting FROM evidence
        """;

    internal static Task<DateOnly[]> SymptomaticHeadacheDays(NpgsqlConnection connection, NpgsqlTransaction snapshot,
        DateOnly from, DateOnly to, TimeZoneInfo zone, CancellationToken ct) =>
        SymptomaticDays(connection, snapshot, from, to, zone, null, ct);

    internal static async Task<DateOnly[]> SymptomaticDays(NpgsqlConnection connection, NpgsqlTransaction snapshot,
        DateOnly from, DateOnly to, TimeZoneInfo zone, string? symptom, CancellationToken ct)
    {
        var episodes = await connection.QueryAsync<SymptomEpisode>(new CommandDefinition(SymptomEpisode.Query(symptom != null), new
        {
            start = Database.Midnight(from, zone), until = Database.Midnight(to.AddDays(1), zone), symptom,
        }, snapshot, cancellationToken: ct));
        return SymptomEpisode.SymptomaticDays(episodes, from, to, zone).ToArray();
    }
}
