using System.Data;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;

namespace Life;

sealed record GarminRecoveryComparisonRequest([property: JsonRequired] DateOnly Day);
[JsonNumberHandling(JsonNumberHandling.Strict)]
sealed record GarminRecoveryComparisonMetric(string Metric, double? Stored, double? FromApi, string ApiStatus, string Status);
sealed record GarminRecoveryComparisonReport(DateOnly Day, string Zone, DateTime CheckedAt, bool Excluded,
    GarminRecoveryComparisonMetric[] Metrics);

static class GarminRecoveryComparison
{
    sealed record Scope(string? Secret, bool Excluded);
    sealed record StoredMetric(string Metric, double? Value, long Samples);
    sealed record FreshMetric(double? Value, string Status);

    internal static async Task<IResult> Run(Guid id, GarminRecoveryComparisonRequest input, NpgsqlDataSource db,
        SourceReader reader, IHttpClientFactory clients, TimeZoneInfo zone, CancellationToken ct)
    {
        var day = input.Day;
        var checkedAt = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(checkedAt, zone));
        if (day.Year < 1990 || day > today) throw new ArgumentException("Select a past or current local date.");

        Scope? source;
        await using (var connection = await db.OpenConnectionAsync(ct))
            source = await ReadScope(id, day, connection, null, ct);
        if (source == null) return Results.NotFound();
        if (source.Excluded) return Excluded();

        var fresh = await ReadFresh(id, source.Secret, day, reader, clients, ct);

        // Check for erasure or credential rotation while the provider was responding.
        await using var saved = await db.OpenConnectionAsync(ct);
        await using var snapshot = await saved.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await saved.ExecuteAsync(new CommandDefinition("SET TRANSACTION READ ONLY", transaction: snapshot, cancellationToken: ct));
        var current = await ReadScope(id, day, saved, snapshot, ct);
        if (current == null) return Results.NotFound();
        if (current.Excluded) return Excluded();
        if (current.Secret != source.Secret) return Results.Conflict();

        var stored = await saved.QueryAsync<StoredMetric>(new CommandDefinition(GarminRecoveryCoverage.Observations + """
            SELECT m.metric,CASE WHEN o.samples=1 THEN o.value END AS value,coalesce(o.samples,0) AS samples
            FROM metrics m LEFT JOIN observations o USING(metric) ORDER BY m.metric
            """, new { id, from = day, to = day }, snapshot, cancellationToken: ct));
        var metrics = stored.Select(row => Compare(row, fresh[row.Metric])).ToArray();
        await snapshot.CommitAsync(ct);
        return Results.Ok(new GarminRecoveryComparisonReport(day, zone.Id, checkedAt, false, metrics));

        IResult Excluded() => Results.Ok(new GarminRecoveryComparisonReport(day, zone.Id, checkedAt, true, []));
    }

    static Task<Scope?> ReadScope(Guid id, DateOnly day, NpgsqlConnection connection, NpgsqlTransaction? tx, CancellationToken ct) =>
        connection.QuerySingleOrDefaultAsync<Scope>(new CommandDefinition("""
            SELECT a.secret,EXISTS(SELECT FROM excluded_days x WHERE x.source_id=s.id AND x.day=@day) AS excluded
            FROM sources s LEFT JOIN garmin_account a ON a.singleton WHERE s.id=@id AND s.kind='garmin'
            """, new { id, day }, tx, cancellationToken: ct));

    static GarminRecoveryComparisonMetric Compare(StoredMetric row, FreshMetric fresh)
    {
        var status = row.Samples > 1 ? "ambiguousStored" : fresh.Status is not ("available" or "empty") ? "unverified"
            : (row.Value, fresh.Value) switch
            {
                (null, null) => "bothMissing",
                (null, _) => "onlyApi",
                (_, null) => "onlyStored",
                _ when row.Value == fresh.Value => "matching",
                _ => "different",
            };
        return new(row.Metric, row.Value, fresh.Value, fresh.Status, status);
    }

    static async Task<Dictionary<string, FreshMetric>> ReadFresh(Guid id, string? secret, DateOnly day,
        SourceReader reader, IHttpClientFactory clients, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        using var client = clients.CreateClient("sources");
        var source = new SourceRow(id, "garmin", SourceReader.GarminBaseUrl, secret ?? "", "", 0, 0);
        var results = new Dictionary<string, FreshMetric>();
        string? blocked = string.IsNullOrEmpty(secret) ? "credentialUnavailable" : null;
        await Read(GarminRecoveryDataset.Sleep, "sleep", "score");
        await Read(GarminRecoveryDataset.Hrv, "hrv");
        await Read(GarminRecoveryDataset.Heart, "rest");
        return results;

        async Task Read(GarminRecoveryDataset dataset, params string[] metrics)
        {
            Batch? batch = null;
            string? problem = blocked;
            if (problem == null)
            {
                try { batch = await reader.FetchGarminRecovery(client, source, day, dataset, limit.Token); }
                catch (SourceProblem error) when (error.Status == HttpStatusCode.TooManyRequests)
                { blocked = problem = "rateLimited"; }
                catch (SourceProblem error) when (error.Authentication) { blocked = problem = "authentication"; }
                catch (CryptographicException) { blocked = problem = "credentialUnavailable"; }
                catch (Exception error) when (error is SourceProblem or HttpRequestException or JsonException or IOException
                    or InvalidOperationException or ArgumentOutOfRangeException || error is OperationCanceledException && !ct.IsCancellationRequested)
                { problem = "unavailable"; }
            }
            foreach (var metric in metrics)
            {
                var value = batch == null ? null : SourceReader.GarminRecoveryValue(batch, metric);
                results[metric] = new(value, problem ?? (value.HasValue ? "available" : "empty"));
            }
        }
    }
}
