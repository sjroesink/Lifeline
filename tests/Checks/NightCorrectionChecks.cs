using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class NightCorrectionChecks
{
    static readonly DateOnly Day = new(2006, 8, 2);
    static string Path(Guid source) => $"days/{Day:yyyy-MM-dd}/sources/{source}/sleep-correction";

    internal static async Task Seed(HttpClient api, NpgsqlConnection sql, Guid source)
    {
        async Task Sync(int seconds, int score)
        {
            await using var tx = await sql.BeginTransactionAsync();
            await SyncWorker.Store(sql, tx, new SourceRow(source, "garmin", "", "", "", 60, 0), Day,
                new Batch("sleep", JsonSerializer.SerializeToElement(new { seconds, score }), [], new Night(null, null, seconds, score)));
            await tx.CommitAsync();
        }
        await Sync(21000, 71);
        var edit = new NightCorrections.SleepCorrectionEdit(0, 21000, 71, 21600, 0);
        if ((await api.PutAsJsonAsync(Path(source), edit with { Score = 101 })).StatusCode != HttpStatusCode.BadRequest
            || (await api.PutAsJsonAsync(Path(source), new { expectedRevision = 0 })).StatusCode != HttpStatusCode.BadRequest
            || (await api.PutAsJsonAsync(Path(Guid.NewGuid()), edit)).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("Invalid, incomplete and unrelated night corrections must be rejected.");
        var responses = await Task.WhenAll(api.PutAsJsonAsync(Path(source), edit), api.PutAsJsonAsync(Path(source), edit));
        if (responses.Any(r => r.StatusCode != HttpStatusCode.NoContent)
            || (await api.PutAsJsonAsync(Path(source), edit with { Score = 50 })).StatusCode != HttpStatusCode.Conflict)
            throw new Exception("Concurrent delivery must commit exactly one owner revision and reject conflicting edits.");
        await Sync(21800, 78);
        var detail = (await api.GetFromJsonAsync<NightCorrections.SleepCorrectionDetail>(Path(source)))!;
        if (detail.Original != new NightCorrections.ImportedSleepValues(21800, 78) || detail.Latest?.Version != 1
            || detail.Latest.OriginalSeconds != 21000 || detail.Latest.OriginalScore != 71)
            throw new Exception("Reimport must preserve both the current source values and the original values seen by the owner.");
        var stale = edit with { ExpectedRevision = 1, Seconds = null };
        if ((await api.PutAsJsonAsync(Path(source), stale)).StatusCode != HttpStatusCode.Conflict)
            throw new Exception("A stale source snapshot must not overwrite a newer import.");
        var current = stale with { OriginalSeconds = 21800, OriginalScore = 78 };
        (await api.PutAsJsonAsync(Path(source), current)).EnsureSuccessStatusCode();
        await VerifyRestored(api, sql, source);
        (await api.PutAsJsonAsync(Path(source), current with { ExpectedRevision = 2, Score = null })).EnsureSuccessStatusCode();
        if (await sql.ExecuteScalarAsync<double>("SELECT score FROM effective_nights WHERE day=@Day AND source_id=@source", new { Day, source }) != 78)
            throw new Exception("Removing the last correction must restore the latest imported value.");
        (await api.PutAsJsonAsync(Path(source), current with { ExpectedRevision = 3 })).EnsureSuccessStatusCode();
    }

    internal static async Task VerifyRestored(HttpClient api, NpgsqlConnection sql, Guid source)
    {
        var detail = (await api.GetFromJsonAsync<NightCorrections.SleepCorrectionDetail>(Path(source)))!;
        var daily = await api.GetFromJsonAsync<JsonElement>("days/2006-08-02");
        var night = daily.GetProperty("night");
        var report = (await api.GetFromJsonAsync<CaffeineReport>("analyses/compare?end=2006-08-02&days=1&outcome=score"))!;
        if (detail.Original.Score != 78 || detail.Latest?.Score != 0 || !night.GetProperty("scoreCorrected").GetBoolean()
            || night.GetProperty("seconds").GetInt32() != 21800 || night.GetProperty("durationCorrected").GetBoolean()
            || night.GetProperty("score").GetDouble() != 0 || report.Groups.Single().Median != 0
            || await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM night_corrections WHERE source_id=@source AND day=@Day", new { source, Day }) != detail.Latest.Version)
            throw new Exception("The archive, day card and analyses must preserve originals and apply the active per-field correction.");
    }
}
