using Dapper;
using Npgsql;
using System.Text.Json.Serialization;

namespace Life;

static class NightCorrections
{
    internal sealed record SleepCorrectionEdit(
        [property: JsonRequired] int ExpectedRevision,
        [property: JsonRequired] int? OriginalSeconds,
        [property: JsonRequired] double? OriginalScore,
        [property: JsonRequired] int? Seconds,
        [property: JsonRequired] double? Score);
    internal sealed record ImportedSleepValues(int? Seconds, double? Score);
    internal sealed record SleepCorrectionRevision(int Version, DateTime RecordedAt, int? OriginalSeconds, double? OriginalScore,
        int? Seconds, double? Score);
    internal sealed record SleepCorrectionDetail(ImportedSleepValues Original, SleepCorrectionRevision? Latest);

    const string Original = """
        SELECT seconds,score FROM nights n WHERE source_id=@source AND day=@day
            AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=n.source_id AND x.day=n.day)
        """;
    const string Latest = """
        SELECT revision AS version,recorded_at AS RecordedAt,original_seconds AS OriginalSeconds,
            original_score AS OriginalScore,seconds,score FROM night_corrections
        WHERE source_id=@source AND day=@day ORDER BY revision DESC LIMIT 1
        """;

    internal static void Map(RouteGroupBuilder api)
    {
        const string path = "/days/{day}/sources/{source:guid}/sleep-correction";
        api.MapGet(path, Read).Produces<SleepCorrectionDetail>().Produces(404);
        api.MapPut(path, Save).Produces(204).Produces(400).Produces(404).Produces(409);
    }

    static async Task<IResult> Read(DateOnly day, Guid source, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var args = new { source, day };
        var original = await c.QuerySingleOrDefaultAsync<ImportedSleepValues>(new CommandDefinition(Original, args, tx, cancellationToken: ct));
        if (original == null) return Results.NotFound();
        var latest = await c.QuerySingleOrDefaultAsync<SleepCorrectionRevision>(new CommandDefinition(Latest, args, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.Ok(new SleepCorrectionDetail(original, latest));
    }

    static async Task<IResult> Save(DateOnly day, Guid source, SleepCorrectionEdit input, NpgsqlDataSource db, CancellationToken ct)
    {
        if (input.ExpectedRevision < 0 || input.Seconds is < 0
            || input.Score is double score && (!double.IsFinite(score) || score is < 0 or > 100))
            throw new ArgumentException("Choose a valid correction revision, sleep duration and score.");
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var args = new { source, day, input.OriginalSeconds, input.OriginalScore, input.Seconds, input.Score };
        var original = await c.QuerySingleOrDefaultAsync<ImportedSleepValues>(new CommandDefinition(Original + " FOR UPDATE OF n", args, tx, cancellationToken: ct));
        if (original == null) return Results.NotFound();
        var latest = await c.QuerySingleOrDefaultAsync<SleepCorrectionRevision>(new CommandDefinition(Latest, args, tx, cancellationToken: ct));
        bool sameEdits = latest?.Seconds == input.Seconds && latest?.Score == input.Score;
        if (latest != null && latest.Version - 1 == input.ExpectedRevision && sameEdits
            && latest.OriginalSeconds == input.OriginalSeconds && latest.OriginalScore == input.OriginalScore)
            return Results.NoContent();
        if ((latest?.Version ?? 0) != input.ExpectedRevision || original.Seconds != input.OriginalSeconds || original.Score != input.OriginalScore)
            return Results.Conflict(new { error = "The source or correction changed. Reload the night before editing." });
        if (!sameEdits)
            await c.ExecuteAsync(new CommandDefinition("""
                INSERT INTO night_corrections(source_id,day,revision,original_seconds,original_score,seconds,score)
                VALUES(@source,@day,@version,@OriginalSeconds,@OriginalScore,@Seconds,@Score)
                """, new { source, day, version = input.ExpectedRevision + 1, input.OriginalSeconds, input.OriginalScore,
                    input.Seconds, input.Score }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
