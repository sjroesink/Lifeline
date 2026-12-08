using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Life;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

var adminConnection = Environment.GetEnvironmentVariable("LIFE_TEST_DB")
    ?? throw new Exception(
        "Set LIFE_TEST_DB to a PostgreSQL test server with CREATEDB permission."
    );
var name = "life_test_" + Guid.NewGuid().ToString("N");
var prepareRecovery = args.Contains("--prepare-benchmark-recovery");
if (prepareRecovery && Environment.GetEnvironmentVariable("LIFE_BENCHMARK") != "1")
    throw new ArgumentException("Recovery preparation requires the five-year benchmark.");
var checksPassed = false;
await using var admin = new NpgsqlConnection(adminConnection);
await admin.OpenAsync();
await admin.ExecuteAsync("CREATE DATABASE " + name);
var connection = new NpgsqlConnectionStringBuilder(adminConnection)
{
    Database = name,
}.ConnectionString;
var keyPath = Directory.CreateTempSubdirectory("life-check-");
try
{
    GoogleTimelineDeviceChecks.Run();
    RouteTrackChecks.CheckTravelEvidence();
    await using var db = NpgsqlDataSource.Create(connection);
    await Database.Initialize(db);
    await using var sql = await db.OpenConnectionAsync();
    var ledger = Directory.CreateDirectory(Path.Combine(keyPath.FullName, "future-ledger"));
    var futureMarker = new Erasure(Guid.NewGuid(), null, "future-kind");
    await File.WriteAllTextAsync(
        Path.Combine(ledger.FullName, "marker.json"),
        JsonSerializer.Serialize(futureMarker)
    );
    var privacyConfiguration = new Microsoft.Extensions.Configuration.ConfigurationManager();
    privacyConfiguration["PRIVACY_DIRECTORY"] = ledger.FullName;
    try
    {
        await new Privacy(privacyConfiguration).Reapply(db);
        throw new Exception("Recovery must stop for an unsupported erasure marker.");
    }
    catch (InvalidDataException)
    {
        Check(
            !await sql.ExecuteScalarAsync<bool>(
                "SELECT EXISTS(SELECT FROM erased_entries WHERE id=@Id)",
                futureMarker
            ),
            "recovery rejects future deletion types without treating them as journal entries"
        );
    }
    var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");
    var coffeeLabel = JournalLabels.Get("Coffee");
    var ingredientField = Catalog
        .Builtins.Single(t => t.Key == "meal")
        .Fields.Single(f => f.Kind == "ingredients");
    bool ValidFood(string json) =>
        Catalog.Accepts(ingredientField, JsonSerializer.Deserialize<JsonElement>(json));
    Check(
        ValidFood(
            """[{"name":"oats"},{"name":"water","grams":50,"portionOrigin":"measured","kcal":0,"nutritionOrigin":"reference","reference":"test label v1"}]"""
        )
            && ValidFood("""[{"name":"oats","grams":40,"kcal":380}]""")
            && !ValidFood("""[{"name":"oats","grams":0}]""")
            && !ValidFood("""[{"name":"oats","portionOrigin":"estimated"}]""")
            && !ValidFood("""[{"name":"oats","nutritionOrigin":"reference","reference":" "}]"""),
        "ingredient amounts can be unknown, and measured portions and reference values retain their provenance"
    );
    const string householdEstimate = """
        [{"name":"greens","grams":15,"portionOrigin":"estimated","portionReference":{"source":"fixture","foodId":1,"portionId":2,"description":"cup","referenceAmount":0.5,"referenceGrams":10,"quantity":0.75}}]
        """;
    Check(ValidFood(householdEstimate)
        && !ValidFood(householdEstimate.Replace("\"grams\":15", "\"grams\":16"))
        && !ValidFood(householdEstimate.Replace("\"estimated\"", "\"measured\""))
        && !ValidFood(householdEstimate.Replace("\"referenceAmount\":0.5", "\"referenceAmount\":0"))
        && !ValidFood(householdEstimate.Replace("\"portionId\":2", "\"portionId\":null")),
        "household portion snapshots must identify their source and reproduce the estimated weight");
    var reviewedFood = DraftAssistant.ReviewPortions(
        JsonSerializer.Deserialize<JsonElement>(
            """[{"name":"oats"},{"name":"milk","grams":100,"portionOrigin":"measured","kcal":60}]"""
        )
    );
    Check(
        !reviewedFood[0].TryGetProperty("grams", out _)
            && reviewedFood[1].GetProperty("portionOrigin").GetString() == "estimated"
            && !reviewedFood[1].TryGetProperty("kcal", out _),
        "AI portions remain estimated until review and unsupported nutrition claims are discarded"
    );
    Check(
        DraftAssistant.ShouldSkipFragment(coffeeLabel, "Ik heb geen koffie gedronken.", "Ik heb geen koffie gedronken.")
            && DraftAssistant.ShouldSkipFragment(coffeeLabel, "koffie", "Thee gedronken, maar ik had geen koffie.")
            && !DraftAssistant.ShouldSkipFragment(coffeeLabel, "koffie", "Ik had geen koffie. Later dronk ik koffie.")
            && !DraftAssistant.ShouldSkipFragment(coffeeLabel, "koffie", "Ik dronk koffie zonder suiker.")
            && !DraftAssistant.ShouldSkipFragment(
                coffeeLabel,
                "Geen koffie bij het ontbijt, maar later wel een kop.",
                "Geen koffie bij het ontbijt, maar later wel een kop."
            ),
        "explicit absence applies only to a whole negative statement about the same entry type"
    );
    Check(
        DraftAssistant.ShouldSkipFragment(coffeeLabel, "koffie", "Mijn partner dronk koffie.")
            && !DraftAssistant.ShouldSkipFragment(coffeeLabel, "Mijn partner dronk koffie", "Mijn partner dronk koffie samen met mij.")
            && !DraftAssistant.ShouldSkipFragment(coffeeLabel, "koffie", "Mijn partner en ik dronken koffie.")
            && !DraftAssistant.ShouldSkipFragment(coffeeLabel, "koffie", "Hij dronk koffie. Daarna dronk ik koffie."),
        "clear third-person events are excluded while shared events and ambiguous repeated excerpts stay reviewable"
    );
    Check(
        DraftAssistant.HasQuotedTime("08:15", "Om 08:15 thee.")
            && DraftAssistant.HasQuotedTime("half negen", "Gisteren om half negen.")
            && !DraftAssistant.HasQuotedTime("08:15", "Vanmiddag thee.")
            && !DraftAssistant.HasQuotedTime("Vanmiddag", "Vanmiddag thee."),
        "draft timestamps need a clock expression quoted from the owner's original text"
    );
    var timeDraft = JsonSerializer.SerializeToElement(new
    {
        fragment = "dronk ik water", timeQuote = "08:15", observedAt = "2026-03-29T19:00",
    });
    var timingInput = new DraftRequest("local", "Gisteren om 08:15 dronk ik water.", "2026-03-29T17:00:00Z");
    Check(
        DraftTiming.Read(timingInput, timeDraft, zone).ObservedAt?.UtcDateTime == new DateTime(2026, 3, 28, 7, 15, 0)
            && DraftTiming.Read(timingInput with { Text = "Vandaag om 02:15 dronk ik water." }, timeDraft, zone).ObservedAt == null
            && DraftTiming.Read(timingInput with { Text = "Om 08:15 dronk ik water." }, timeDraft, zone).ObservedAt == null,
        "explicit source dates use historical zone rules and a mismatched model clock stays unknown"
    );
    DraftTiming Timing(string text, string fragment, string quote = "08:15", string proposed = "2026-03-29T08:15") =>
        DraftTiming.Read(timingInput with { Text = text }, JsonSerializer.SerializeToElement(new { fragment, timeQuote = quote, observedAt = proposed }), zone);
    Check(Timing("Om 08:15 brood gegeten, drie koppen koffie gedronken en vanmiddag lichte hoofdpijn gehad.", "drie koppen koffie gedronken") == new DraftTiming(null, null)
        && Timing("Om 08:15 brood gegeten, drie koppen koffie gedronken en vanmiddag lichte hoofdpijn gehad.", "lichte hoofdpijn gehad") ==
            new DraftTiming(null, new(new DateOnly(2026, 3, 29), "vanmiddag"))
        && Timing("Om 08:15 koffie. Gistermiddag water.", "unknown excerpt") == new DraftTiming(null, null)
        && Timing("Gisteren om 8.15 thee gedronken.", "thee gedronken").ObservedAt?.UtcDateTime == new DateTime(2026, 3, 28, 7, 15, 0)
        && Timing("Gistermiddag water. Vandaag water.", "water") == new DraftTiming(null, null)
        && Timing("Om 09.15 water gedronken.", "water gedronken", "09.15").ObservedAt == null,
        "drafts keep clocks and relative day hints with their source event and reject unrelated, ambiguous or mismatched evidence");
    Check(Timing("Om acht uur brood gegeten, koffie gedronken.", "brood gegeten").ClockHint?.Clocks is ["08:00", "20:00"]
        && Timing("Om acht uur brood gegeten, koffie gedronken.", "koffie gedronken").ClockHint == null
        && Timing("Gisteren om kwart voor één water.", "water").ClockHint?.Clocks is ["00:45", "12:45"]
        && Timing("Om half twaalf koffie.", "koffie").ClockHint?.Clocks is ["11:30", "23:30"]
        && Timing("Om 22 uur thee.", "thee").ClockHint?.Clocks is ["22:00"],
        "spoken whole, half and quarter hours retain their clock interpretation until the owner selects a dated time");
    var fold = DraftTiming.Read(timingInput with { Reference = "2026-10-25T18:00:00Z", Text = "Vandaag om 02:30 dronk ik water." }, timeDraft, zone);
    Check(fold.ObservedAt == null && fold.ClockHint?.Clocks is ["02:30"] &&
        Timing("Vandaag om 09:00 tot half twaalf water.", "water").ObservedAt == null,
        "a repeated source clock needs an offset choice and conflicting clock expressions cannot pick an instant");
    Check(
        DraftAssistant.ResolveLocalTime("2026-03-28T08:15", zone)?.UtcDateTime
            == new DateTime(2026, 3, 28, 7, 15, 0, DateTimeKind.Utc)
            && DraftAssistant.ResolveLocalTime("2026-03-29T09:00", zone)?.UtcDateTime
                == new DateTime(2026, 3, 29, 7, 0, 0, DateTimeKind.Utc)
            && DraftAssistant.ResolveLocalTime("2026-03-29T02:30", zone) == null
            && DraftAssistant.ResolveLocalTime("2026-10-25T02:30", zone) == null
            && DraftAssistant.ResolveLocalTime("2026-10-25", zone) == null,
        "draft timestamps use historical offsets and leave ambiguous, missing or nonexistent clock times for review"
    );
    Check(
        (
            Database.Midnight(new(2026, 3, 30), zone) - Database.Midnight(new(2026, 3, 29), zone)
        ).TotalHours == 23,
        "23-hour local day at the spring transition"
    );
    Check(
        (
            Database.Midnight(new(2026, 10, 26), zone) - Database.Midnight(new(2026, 10, 25), zone)
        ).TotalHours == 25,
        "25-hour local day at the autumn transition"
    );
    var keys = DataProtectionProvider.Create(keyPath, o => o.SetApplicationName("Life"));
    await WeatherChecks.Run(sql, db, keys, zone);
    var secret = keys.CreateProtector("source-credentials").Protect("synthetic-fixture");
    var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
    var ha = Guid.NewGuid();
    var garmin = Guid.NewGuid();
    foreach (var (id, kind) in new[] { (ha, "ha"), (garmin, "garmin") })
        await sql.ExecuteAsync(
            """
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day)
            VALUES(@id,@kind,@kind,'http://fixture.invalid',@secret,'sensor.room',10,@today,@today)
            """,
            new
            {
                id,
                kind,
                secret,
                today,
            }
        );
    // Recreate the previous schema state in this disposable database and run the real upgrade.
    await sql.ExecuteAsync(
        "DROP TABLE garmin_account; DELETE FROM migrations WHERE name LIKE '%.011.sql'"
    );
    await Database.Initialize(db);
    Check(
        await sql.ExecuteScalarAsync<string>("SELECT secret FROM garmin_account") == secret
            && await sql.ExecuteScalarAsync<string>(
                "SELECT secret FROM sources WHERE id=@garmin",
                new { garmin }
            ) == "",
        "upgrade reuses the protected Garmin key and preserves the source identity"
    );
    var fixture = new Fixture(today, zone);
    var reader = new SourceReader(fixture, keys, zone);
    var worker = new SyncWorker(db, reader, zone, NullLogger<SyncWorker>.Instance);
    Check(
        await worker.RunOne(default) && await worker.RunOne(default),
        "both sources synchronized"
    );
    Check(
        await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM source_windows") == 4,
        "four dataset windows recorded"
    );
    Check(
        await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM nights WHERE seconds=25200") == 1,
        "Garmin sleep parsed"
    );
    Check(
        await sql.ExecuteScalarAsync<bool>(
            """
            SELECT EXISTS(SELECT FROM points WHERE source_id=@garmin AND day=@today AND dataset='sleep'
                AND metric='sleep.respiration' AND value=15.5 AND unit='/min')
            AND EXISTS(SELECT FROM points WHERE source_id=@garmin AND day=@today AND dataset='sleep'
                AND metric='unmeasurableSleepSeconds' AND value=0 AND unit='s')
            """, new { garmin, today }
        ),
        "nightly respiration and an explicitly reported zero unclassified duration are preserved"
    );
    Check(
        await sql.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM points WHERE metric='hrv.night' AND value=46"
        ) == 1,
        "HRV parsed"
    );
    Check(
        !await sql.ExecuteScalarAsync<bool>(
            "SELECT EXISTS(SELECT FROM raw_records WHERE payload::text LIKE '%housemate%')"
        ),
        "Home Assistant selection precedes raw storage"
    );
    var pointCount = await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM points");
    var beforeTrial = await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM sync_jobs");
    var trial = JsonSerializer.SerializeToElement(
        await GarminTrial.Compare(today, today, true, db, reader, fixture, zone), Database.Json);
    Check(trial.GetProperty("metrics").GetProperty("sleep").GetProperty("match").GetInt32() == 1
        && trial.GetProperty("metrics").GetProperty("score").GetProperty("bothMissing").GetInt32() == 1
        && trial.GetProperty("earliestActivity").GetString() == "2012-02-29"
        && beforeTrial == await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM sync_jobs")
        && pointCount == await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM points"),
        "read-only Garmin trial compares fresh measurements and preserves the local calendar of the earliest activity");
    Check(GarminTrial.FirstActivityDate(JsonSerializer.Deserialize<JsonElement>("[]")) == null,
        "a Garmin account without activities has no inferred start date");
    var liveReader = new SourceReader(fixture, keys, zone);
    async Task<GarminRecoveryComparisonReport> CompareRecovery(DateOnly day) => (GarminRecoveryComparisonReport)
        ((Microsoft.AspNetCore.Http.IValueHttpResult)await GarminRecoveryComparison.Run(garmin, new(day), db,
            liveReader, fixture, zone, default)).Value!;
    var tokenRequests = fixture.TokenRequests;
    var live = await Task.WhenAll(CompareRecovery(today), CompareRecovery(today));
    var metrics = live[0].Metrics.ToDictionary(metric => metric.Metric);
    Check(fixture.TokenRequests == tokenRequests + 1 && live.All(report => report.Metrics.SequenceEqual(live[0].Metrics))
        && metrics["sleep"] == new GarminRecoveryComparisonMetric("sleep", 25200, 25200, "available", "matching")
        && metrics["score"] == new GarminRecoveryComparisonMetric("score", null, null, "empty", "bothMissing")
        && metrics["hrv"].Stored == 46 && metrics["rest"].Stored == 53,
        "live recovery shares a token across concurrent reads and compares each normalized metric independently");
    fixture.HrvProblem = HttpStatusCode.ServiceUnavailable;
    metrics = (await CompareRecovery(today)).Metrics.ToDictionary(metric => metric.Metric);
    Check(metrics["hrv"] == new GarminRecoveryComparisonMetric("hrv", 46, null, "unavailable", "unverified")
        && metrics["rest"].Status == "matching", "a single provider error preserves the other recovery comparisons");
    var heartRequests = fixture.HeartRequests;
    fixture.HrvProblem = HttpStatusCode.TooManyRequests;
    metrics = (await CompareRecovery(today)).Metrics.ToDictionary(metric => metric.Metric);
    Check(metrics["hrv"].ApiStatus == "rateLimited" && metrics["rest"].ApiStatus == "rateLimited"
        && fixture.HeartRequests == heartRequests && beforeTrial == await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM sync_jobs")
        && pointCount == await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM points"),
        "a rate limit stops further Garmin requests and leaves imports and stored measurements alone");
    fixture.HrvProblem = null;
    var changedSecret = keys.CreateProtector("source-credentials").Protect("rotated-fixture-key");
    fixture.BeforeHeartResponse = () => sql.ExecuteAsync("UPDATE garmin_account SET secret=@changedSecret", new { changedSecret });
    var staleComparison = await GarminRecoveryComparison.Run(garmin, new(today), db, liveReader, fixture, zone, default);
    Check(staleComparison is Microsoft.AspNetCore.Http.IStatusCodeHttpResult { StatusCode: 409 },
        "provider responses are discarded if the key changes while fetching");
    fixture.BeforeHeartResponse = null;
    await sql.ExecuteAsync("UPDATE garmin_account SET secret=@secret", new { secret });
    var omitted = today.AddDays(-19);
    await sql.ExecuteAsync("INSERT INTO excluded_days VALUES(@garmin,@omitted)", new { garmin, omitted });
    fixture.Reject = true;
    var excludedTrial = JsonSerializer.SerializeToElement(
        await GarminTrial.Compare(omitted, omitted, false, db, reader, fixture, zone), Database.Json);
    Check(excludedTrial.GetProperty("checkedDays").GetInt32() == 0
        && excludedTrial.GetProperty("excludedDays").GetInt32() == 1
        && !excludedTrial.GetProperty("firstGarminDay").EnumerateObject().Any(),
        "an erased Garmin day is excluded before requesting live measurements");
    var beforeExcluded = fixture.Requests;
    var excludedLive = await CompareRecovery(omitted);
    Check(excludedLive.Excluded && excludedLive.Metrics.Length == 0 && beforeExcluded == fixture.Requests,
        "excluded recovery dates are skipped before calling the provider");
    fixture.Reject = false;
    await sql.ExecuteAsync("DELETE FROM excluded_days WHERE source_id=@garmin AND day=@omitted", new { garmin, omitted });
    await sql.ExecuteAsync("UPDATE sync_jobs SET due_at=now()");
    await Task.WhenAll(worker.RunOne(default), worker.RunOne(default));
    Check(
        await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM points") == pointCount,
        "concurrent replay is idempotent"
    );
    fixture.Reject = true;
    await sql.ExecuteAsync("UPDATE sync_jobs SET due_at=now() WHERE source_id=@ha", new { ha });
    await worker.RunOne(default);
    Check(
        await sql.ExecuteScalarAsync<bool>("SELECT paused FROM sources WHERE id=@ha", new { ha }),
        "unauthorized response pauses the connection"
    );
    await sql.ExecuteAsync("UPDATE sources SET paused=true");
    var port = FreePort();
    var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
    var start = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    start.ArgumentList.Add(typeof(Catalog).Assembly.Location);
    start.Environment["ConnectionStrings__Database"] = connection;
    start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:" + port;
    start.Environment["OWNER_PASSWORD"] = password;
    start.Environment["LOCAL_HTTP"] = "true";
    start.Environment["KEY_DIRECTORY"] = keyPath.FullName;
    var basemapFile = Path.Combine(keyPath.FullName, "test-basemap.pmtiles");
    var mapBytes = new byte[256];
    "PMTiles\x03"u8.CopyTo(mapBytes);
    await File.WriteAllBytesAsync(basemapFile, mapBytes);
    start.Environment["BASEMAP_FILE"] = basemapFile;
    var androidMapDirectory = Directory.CreateDirectory(Path.Combine(keyPath.FullName, "android-map"));
    start.Environment["ANDROID_MAP_DIR"] = androidMapDirectory.FullName;
    await using var whisper = await DictationChecks.StartFixture();
    await using var homeFixture = await HomeFieldChecks.StartFixture();
    start.Environment["HA_URL"] = homeFixture.Urls.Single();
    var speechFile = Environment.GetEnvironmentVariable("LIFE_TEST_WHISPER_WAV");
    start.Environment["WHISPER_URL"] =
        speechFile == null
            ? whisper.Urls.Single()
            : Environment.GetEnvironmentVariable("LIFE_TEST_WHISPER_URL")
                ?? "http://127.0.0.1:5189";
    var evaluationModel = Environment.GetEnvironmentVariable("LIFE_TEST_OLLAMA_MODEL");
    if (!string.IsNullOrWhiteSpace(evaluationModel))
    {
        var modelServer = new Uri(
            Environment.GetEnvironmentVariable("LIFE_TEST_OLLAMA_URL") ?? "http://127.0.0.1:11434"
        );
        if (!modelServer.IsLoopback)
            throw new Exception("The model evaluation requires a loopback Ollama server.");
        start.Environment["OLLAMA_URL"] = modelServer.AbsoluteUri;
        start.Environment["OLLAMA_MODEL"] = evaluationModel;
    }
    start.Environment["HTTPS_PROXY"] = "http://127.0.0.1:1";
    start.Environment["NO_PROXY"] = "localhost,127.0.0.1";
    using var process = Process.Start(start)!;
    var childErrors = new StringBuilder();
    process.OutputDataReceived += (_, _) => { };
    process.ErrorDataReceived += (_, e) => childErrors.AppendLine(e.Data);
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    try
    {
        using var http = new HttpClient
        {
            BaseAddress = new Uri("http://127.0.0.1:" + port + "/api/v1/"),
            Timeout = evaluationModel is null ? TimeSpan.FromSeconds(10) : TimeSpan.FromMinutes(4),
        };
        using (var startup = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            HttpRequestException? lastFailure = null;
            try
            {
                while (true)
                {
                    if (process.HasExited)
                        throw new Exception("Test host stopped during startup: " + childErrors);
                    try
                    {
                        using var response = await http.GetAsync("/health/ready", startup.Token);
                        response.EnsureSuccessStatusCode();
                        break;
                    }
                    catch (HttpRequestException error)
                    {
                        lastFailure = error;
                        await Task.Delay(100, startup.Token);
                    }
                }
            }
            catch (OperationCanceledException error) when (startup.IsCancellationRequested)
            {
                throw new TimeoutException("Test host did not become ready within 30 seconds. " + childErrors,
                    lastFailure ?? (Exception)error);
            }
        }
        Check(
            (await http.GetAsync("entries?day=" + today.ToString("yyyy-MM-dd"))).StatusCode
                == HttpStatusCode.Unauthorized,
            "private API requires authentication"
        );
        Check(
            (await http.PostAsJsonAsync("login", new { password })).StatusCode
                == HttpStatusCode.Forbidden,
            "CSRF protection"
        );
        http.DefaultRequestHeaders.Add("X-Life-Request", "1");
        using (var anonymousGarmin = await http.PostAsJsonAsync($"connections/{garmin}/coverage/garmin-recovery/compare", new { day = today }))
            Check(anonymousGarmin.StatusCode == HttpStatusCode.Unauthorized, "live recovery comparison requires the owner session");
        using (var anonymousPlan = await http.PostAsJsonAsync("ai/question-plan", new QuestionPlanRequest("fixture", ["sensor"])))
            Check(anonymousPlan.StatusCode == HttpStatusCode.Unauthorized, "question planning requires the owner session");
        using (var anonymousCorrelationPlan = await http.PostAsJsonAsync("ai/correlation-plan", new QuestionPlanRequest("fixture", ["sensor", "recovery"])))
            Check(anonymousCorrelationPlan.StatusCode == HttpStatusCode.Unauthorized, "correlation planning requires the owner session");
        Check((await http.GetAsync("openapi/v1.json")).StatusCode == HttpStatusCode.Unauthorized,
            "owner API contract requires a signed-in session");
        (await http.PostAsJsonAsync("login", new { password })).EnsureSuccessStatusCode();
        using (var response = await http.GetAsync("openapi/v1.json"))
        {
            response.EnsureSuccessStatusCode();
            var schema = await response.Content.ReadAsStringAsync();
            var document = JsonSerializer.Deserialize<JsonElement>(schema);
            var paths = document.GetProperty("paths");
            var redemption = paths.GetProperty("/api/v1/shares/redeem").GetProperty("post");
            Check(!redemption.TryGetProperty("security", out _) &&
                redemption.GetProperty("responses").TryGetProperty("404", out _) &&
                paths.GetProperty("/api/v1/entries/{id}").GetProperty("patch").GetProperty("parameters")
                    .EnumerateArray().Any(p => p.String("name") == "If-Match" && p.GetProperty("required").GetBoolean()),
                "single-use redemption and owner corrections declare their actual credentials and preconditions");
            Check(response.Headers.CacheControl?.NoStore == true &&
                paths.EnumerateObject().All(p => p.Name.StartsWith("/api/v1/", StringComparison.Ordinal)) &&
                paths.GetProperty("/api/v1/series/{source}/points").GetProperty("get")
                    .GetProperty("responses").GetProperty("200").GetProperty("content")
                    .GetProperty("application/json").GetProperty("schema").GetProperty("oneOf").GetArrayLength() == 2 &&
                document.GetProperty("components").GetProperty("securitySchemes").GetProperty("OwnerSession")
                    .String("name") == "Life.Session", "private owner contract includes both measurement response shapes");
            if (Environment.GetEnvironmentVariable("LIFE_TEST_OPENAPI") is { Length: > 0 } destination)
                await File.WriteAllTextAsync(destination, schema);
        }
        await MobileDeviceChecks.Run(http, sql, androidMapDirectory.FullName);
        var maintenance = await http.GetFromJsonAsync<JsonElement>("maintenance/backup-status");
        Check(maintenance.EnumerateObject().Select(p => p.Name).ToHashSet().SetEquals([
                "checkedAt", "lastBackupAt", "lastVerifiedRestoreAt", "verifiedSnapshotAt"])
            && maintenance.GetProperty("lastBackupAt").ValueKind == JsonValueKind.Null
            && maintenance.GetProperty("lastVerifiedRestoreAt").ValueKind == JsonValueKind.Null,
            "owner backup status reports only timestamps and starts without local evidence");
        var mealId = Guid.NewGuid();
        var portions = JsonSerializer.Deserialize<JsonElement>(
            """[{"name":"oats"},{"name":"milk","grams":80,"portionOrigin":"estimated","kcal":65,"nutritionOrigin":"reference","reference":"fixture label v1"}]"""
        );
        var meal = new
        {
            id = mealId,
            type = "meal",
            typeVersion = 1,
            observedAt = "2012-01-01T10:00:00Z",
            recordedAt = "2012-01-01T11:00:00Z",
            zone = zone.Id,
            values = new
            {
                name = "Fixture meal",
                moment = JournalLabels.Get("Lunch"),
                ingredients = portions,
            },
        };
        (await http.PostAsJsonAsync("entries", meal)).EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("entries", meal)).EnsureSuccessStatusCode();
        var storedMeal = (await http.GetFromJsonAsync<JsonElement>("entries?day=2012-01-01"))
            .EnumerateArray()
            .Single();
        Check(
            JsonElement.DeepEquals(
                storedMeal.GetProperty("values").GetProperty("ingredients"),
                portions
            ),
            "replayed meal retains an unknown portion and the exact reference snapshot once"
        );
        var id = Guid.NewGuid();
        var entry = new
        {
            id,
            type = "coffee",
            typeVersion = 1,
            observedAt = "2026-03-28T15:00:00Z",
            recordedAt = "2026-03-28T16:00:00Z",
            zone = zone.Id,
            values = new { cups = 1, kind = JournalLabels.Get("Caffeinated") },
        };
        var results = await Task.WhenAll(
            http.PostAsJsonAsync("entries", entry),
            http.PostAsJsonAsync("entries", entry)
        );
        Check(results.All(r => r.IsSuccessStatusCode), "duplicate offline request accepted");
        Check(
            await sql.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM entries WHERE id=@id",
                new { id }
            ) == 1,
            "exactly one entry created"
        );
        var revised = entry with { observedAt = "2026-03-28T12:45:00Z" };
        Check(
            (await http.PostAsJsonAsync("entries", revised)).StatusCode == HttpStatusCode.Conflict,
            "conflicting replay rejected"
        );
        var invalid = entry with
        {
            id = Guid.NewGuid(),
            values = new { cups = -1, kind = JournalLabels.Get("Caffeinated") },
        };
        Check(
            (await http.PostAsJsonAsync("entries", invalid)).StatusCode
                == HttpStatusCode.BadRequest,
            "numeric field limits enforced"
        );
        var good = entry with { id = Guid.NewGuid() };
        var dayConfirmation = new
        {
            id = Guid.NewGuid(), type = "journal.headache_free", entry.typeVersion,
            entry.observedAt, entry.recordedAt, entry.zone, values = new { day = "2026-03-28" },
        };
        Check(
            (await http.PostAsJsonAsync("ai/drafts/confirm", new object[] { good, dayConfirmation })).StatusCode
                == HttpStatusCode.BadRequest
                && await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM entries WHERE id=@id", new { good.id }) == 0,
            "a day confirmation requires manual entry and rejects the whole draft batch"
        );
        var failedBatch = await http.PostAsJsonAsync("ai/drafts/confirm", new[] { good, invalid });
        Check(
            failedBatch.StatusCode == HttpStatusCode.BadRequest
                && await sql.ExecuteScalarAsync<int>(
                    "SELECT count(*) FROM entries WHERE id=@id",
                    new { good.id }
                ) == 0,
            "invalid AI draft rolls back the full confirmation"
        );
        (await http.PostAsJsonAsync("ai/drafts/confirm", new[] { good })).EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("ai/drafts/confirm", new[] { good })).EnsureSuccessStatusCode();
        Check(
            await sql.ExecuteScalarAsync<string>(
                "SELECT input_method FROM entries WHERE id=@id",
                new { good.id }
            ) == "ai-confirmed",
            "confirmed AI input retains its provenance"
        );
        await sql.ExecuteAsync("DELETE FROM entries WHERE id=@id", new { good.id });
        var catalog = await http.GetFromJsonAsync<JsonElement>("metrics");
        var issued = await http.PostAsJsonAsync(
            "shares",
            new { tool = "list_metrics", result = new { tool = "list_metrics", selection = "/metrics", result = catalog } }
        );
        issued.EnsureSuccessStatusCode();
        var grant = (await issued.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("grant")
            .GetString();
        Check(
            (
                await http.PostAsJsonAsync("shares/redeem", new { tool = "search_events", grant })
            ).StatusCode == HttpStatusCode.NotFound,
            "grant scoped to a single tool"
        );
        Check(
            (
                await http.PostAsJsonAsync("shares/redeem", new { tool = "list_metrics", grant })
            ).IsSuccessStatusCode
                && (
                    await http.PostAsJsonAsync(
                        "shares/redeem",
                        new { tool = "list_metrics", grant }
                    )
                ).StatusCode == HttpStatusCode.NotFound,
            "grant can only be used once"
        );
        Check(
            Statistics.Spearman([(1, 4), (2, 3), (2, 3), (3, 1)]) == -1
                && Statistics.Spearman([(1, 1), (1, 2)]) == null,
            "rank correlation handles ties"
        );
        var weight = GarminExtra.Parse(
            "weight",
            JsonSerializer.SerializeToElement(
                new[] { new { weight = 72.6, timestampGMT = 1714410000000L } }
            ),
            DateTime.UtcNow
        );
        Check(
            weight.Points.Single().Value == 72.6 && weight.Points.Single().Unit == "kg",
            "official weight unit"
        );
        await sql.ExecuteAsync(
            """
            INSERT INTO nights VALUES(@garmin,'2026-03-29','2026-03-28T22:00Z','2026-03-29T05:30Z',22800,81)
            """,
            new { garmin }
        );
        var day = await http.GetFromJsonAsync<JsonElement>("days/2026-03-29");
        Check(
            day.GetProperty("night").GetProperty("exposure").GetString() == "late",
            "late coffee linked to the following night"
        );
        await sql.ExecuteAsync(
            """
            INSERT INTO source_windows(source_id,dataset,day,record_count) VALUES(@ha,'history','2026-03-29',3);
            INSERT INTO points VALUES
            (@ha,'history','2026-03-29','environment','2026-03-29T00:00Z',18,'18','°C'),
            (@ha,'history','2026-03-29','environment','2026-03-29T01:00Z',null,'unavailable','°C'),
            (@ha,'history','2026-03-29','environment','2026-03-29T03:00Z',20,'20','°C')
            """,
            new { ha }
        );
        day = await http.GetFromJsonAsync<JsonElement>("days/2026-03-29");
        var temperature = day.GetProperty("environment")[0];
        Check(
            temperature.GetProperty("mean").GetDouble() == 19.43
                && temperature.GetProperty("coverage").GetDouble() == 0.467,
            "time-weighted temperature with a sensor gap across a DST transition"
        );
        async Task<HttpResponseMessage> Patch()
        {
            var req = new HttpRequestMessage(HttpMethod.Patch, "entries/" + id)
            {
                Content = JsonContent.Create(revised),
            };
            req.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            return await http.SendAsync(req);
        }
        (await Patch()).EnsureSuccessStatusCode();
        Check(
            (await Patch()).StatusCode == HttpStatusCode.PreconditionFailed,
            "stale correction rejected"
        );
        day = await http.GetFromJsonAsync<JsonElement>("days/2026-03-29");
        Check(
            day.GetProperty("night").GetProperty("exposure").GetString() == "unknown",
            "incomplete day remains unknown"
        );
        var completion = new
        {
            id = Guid.NewGuid(),
            type = "complete",
            typeVersion = 1,
            entry.observedAt,
            entry.recordedAt,
            entry.zone,
            values = new { day = "2026-03-28" },
        };
        (await http.PostAsJsonAsync("entries", completion)).EnsureSuccessStatusCode();
        day = await http.GetFromJsonAsync<JsonElement>("days/2026-03-29");
        Check(
            day.GetProperty("night").GetProperty("exposure").GetString() == "without",
            "explicit unexposed group"
        );
        var comp = await http.GetFromJsonAsync<JsonElement>(
            "analyses/compare?end=2026-03-29&days=7"
        );
        Check(
            comp.GetProperty("differenceMinutes").ValueKind == JsonValueKind.Null,
            "small sample threshold"
        );
        var export = await http.GetStringAsync("export");
        Check(
            export.Contains(id.ToString())
                && !export.Contains(secret)
                && !export.Contains("synthetic-fixture"),
            "export excludes source credentials"
        );
        var experimentId = await ExperimentChecks.Run(http, sql, garmin);
        var seriesExperiment = await ExperimentChecks.CheckSeries(http, sql, ha, garmin);
        var multipleOutcomes = await ExperimentChecks.CheckSecondaryOutcomes(http, ha);
        await ExperimentChecks.CheckCycles(http, sql, ha);
        await JournalStudyChecks.Run(http, sql);
        var customOutcomeExperiment = await JournalStudyChecks.RunCustomFields(http, sql);
        var photos = new MealPhotoChecks();
        await photos.Seed(http);
        var thermostat = await HomeFieldChecks.Run(http, sql, today);
        await HomeEntityHistoryChecks.Run(http, sql, thermostat);
        var recipes = new RecipeChecks();
        await recipes.Seed(http);
        Check(await sql.ExecuteScalarAsync<bool>("""
            SELECT count(*)=1 AND sum(grams)=60 FROM meal_ingredients
            WHERE observed_at='2009-05-01T12:00:00Z' AND food='Oats'
            """), "preparing batches does not increase consumed ingredient totals");
        await NightCorrectionChecks.Seed(http, sql, garmin);
        await GoogleTimelineDeviceChecks.Seed(http);
        var manualVisits = new ManualLocationVisitChecks();
        await manualVisits.Seed(http);
        var manualTrips = new ManualLocationTripChecks();
        await manualTrips.Seed(http);
        var completedDays = await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM entries WHERE type='complete'");
        await JournalExportChecks.Run(http, sql);
        var archive = await http.GetByteArrayAsync("archive");
        await JournalExportChecks.CheckArchive(archive, http);
        (await http.PostAsJsonAsync("routes/erase", new RoutePeriod(new(2004, 11, 2), new(2004, 11, 2)))).EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("screen/erase", new RoutePeriod(new(2001,2,3),new(2001,2,3)))).EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("routes/erase", new RoutePeriod(new(2026,3,28),new(2026,3,28)))).EnsureSuccessStatusCode();
        await GoogleTimelineDeviceChecks.Erase(http);
        await manualVisits.Erase(http);
        await manualTrips.Erase(http);
        await photos.Remove(http);
        using var deletion = new HttpRequestMessage(HttpMethod.Delete, "entries/" + id);
        deletion.Headers.TryAddWithoutValidation("If-Match", "\"2\"");
        (await http.SendAsync(deletion)).EnsureSuccessStatusCode();
        Check(
            (await http.PostAsJsonAsync("entries", entry)).StatusCode == HttpStatusCode.Gone,
            "replay preserves an erasure"
        );
        (
            await http.PostAsJsonAsync("deletions", new { id = ha, day = today })
        ).EnsureSuccessStatusCode();
        Check(
            (
                await http.PostAsJsonAsync(
                    "connections/" + ha + "/sync",
                    new { action = "sync", day = today }
                )
            ).StatusCode == HttpStatusCode.Conflict,
            "excluded source period"
        );
        // Only this test's newly created, randomly named database is cleared.
        await MealPhotoChecks.ResetArchiveTarget(sql);
        using var zip = new ByteArrayContent(archive);
        await MealPhotoChecks.RejectCorruptArchive(archive, http, sql);
        await MealPhotoChecks.CheckEarlierFormats(archive, http, sql);
        zip.Headers.ContentType = new("application/zip");
        var imported = await http.PostAsync("archive/import", zip);
        if (!imported.IsSuccessStatusCode)
            throw new Exception("Archive import: " + await imported.Content.ReadAsStringAsync());
        await photos.AfterRestore(http);
        await GoogleTimelineDeviceChecks.VerifyRestored(http);
        await manualVisits.VerifyRestored(http);
        await manualTrips.VerifyRestored(http);
        await NightCorrectionChecks.VerifyRestored(http, sql, garmin);
        (await http.PostAsJsonAsync("deletions", new { id = garmin, day = "2006-08-02" })).EnsureSuccessStatusCode();
        Check(await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM night_corrections WHERE source_id=@garmin AND day='2006-08-02'", new { garmin }) == 0,
            "erasing the source day also erases every sleep correction revision");
        await recipes.VerifyRestored(http);
        await ExperimentChecks.VerifySeries(http, seriesExperiment);
        await ExperimentChecks.VerifySecondaryOutcomes(http, multipleOutcomes.Id, multipleOutcomes.Phases);
        await JournalStudyChecks.VerifyCustomFields(http, customOutcomeExperiment);
        Check(await sql.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT FROM home_attributes WHERE source_id=@thermostat AND attribute_name='current_temperature' AND unit_attribute='temperature_unit')", new { thermostat }),
            "Portable import preserves the selected thermostat field and unit source.");
        Check(!(await http.GetFromJsonAsync<HomeAccountStatus>("home-assistant/account"))!.Configured,
            "Portable import restores Home Assistant mappings without their shared credential.");
        await HomeEntityHistoryChecks.VerifyStored(sql, thermostat);
        Check(await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM screen_intervals")==2,
            "Portable import restores both retained phone intervals and honors a newer screen erasure.");
        Check((await http.GetFromJsonAsync<RouteTotals>("routes/summary?from=2026-03-28&to=2026-03-30"))!.Points==1,
            "The portable archive restores retained route points and honors newer route erasures.");
        var restoredGpx = (await http.GetFromJsonAsync<LocationTimelineDay>("location-history/day?day=2004-10-31"))!;
        var erasedGpx = (await http.GetFromJsonAsync<LocationTimelineDay>("location-history/day?day=2004-11-02"))!;
        Check(restoredGpx.Phone.Count(point => point.ImportedGpx) == 4 && erasedGpx.Phone.Count == 0,
            "Portable restore retains GPX provenance and respects exclusions made after the backup.");
        Check(
            await sql.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM entries WHERE id=@id",
                new { id }
            ) == 0,
            "earlier archive honors the erasure registry"
        );
        Check(
            await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM entries WHERE type='complete'")
                == completedDays,
            "lossless journal import"
        );
        Check(
            await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM nights WHERE seconds=25200")
                == 1,
            "night restored from CSV"
        );
        Check(
            await sql.ExecuteScalarAsync<bool>(
                "SELECT bool_and(paused AND backfill_day=start_day) FROM sources"
            ),
            "restored sources are paused with their missing queue ready to rebuild from the start"
        );
        await GarminFileChecks.Run(http, sql, garmin);
        var restoredReport = await http.GetFromJsonAsync<JsonElement>(
            "experiments/" + experimentId + "/report?version=1"
        );
        Check(
            restoredReport.GetProperty("difference").GetDouble() == 10
                && restoredReport.GetProperty("intervention").GetProperty("reported").GetInt32()
                    == 1,
            "archive round-trip retains protocol versions and check-ins"
        );
        (await http.DeleteAsync("experiments/" + experimentId)).EnsureSuccessStatusCode();
        Check(
            await sql.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM experiment_days WHERE experiment_id=@id",
                new { id = experimentId }
            ) == 0
                && await sql.ExecuteScalarAsync<int>(
                    "SELECT count(*) FROM erased_experiments WHERE id=@id",
                    new { id = experimentId }
                ) == 1,
            "experiment erasure removes check-ins and persists intent"
        );
        await HomeLiveChecks.Run(http, sql, secret);
        await HomeStatisticsChecks.Run(http, sql, db, keys, secret, zone);
        var catchup = Guid.NewGuid();
        await sql.ExecuteAsync(
            """
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,next_run)
            VALUES(@id,'ha','Offline fixture','http://fixture.invalid','','sensor.fixture',10,CAST(@today AS date)-3,CAST(@today AS date)-3,'infinity');
            INSERT INTO sync_jobs(source_id,day) VALUES(@id,CAST(@today AS date)-3),(@id,@today);
            INSERT INTO excluded_days VALUES(@id,CAST(@today AS date)-1)
            """,
            new { id = catchup, today }
        );
        await worker.RunOne(default);
        Check(
            await sql.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM sync_jobs WHERE source_id=@id",
                new { id = catchup }
            ) == 3,
            "downtime fills an intervening gap even with a newer queued day and skips erased days"
        );
        await sql.ExecuteAsync(
            """
            UPDATE sources SET paused=true WHERE id=@id;
            UPDATE sync_jobs SET due_at='infinity',last_error='Temporary fixture failure'
            WHERE source_id=@id AND day=@today;
            UPDATE sync_jobs SET due_at='infinity' WHERE source_id=@id AND day=@today::date-2
            """,
            new { id = catchup, today }
        );
        var syncPath = $"connections/{catchup}/sync";
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var scheduled = await http.PostAsJsonAsync(
                syncPath,
                new
                {
                    action = "sync-range",
                    from = today.AddDays(-4),
                    to = today,
                }
            );
            var counts = await scheduled.Content.ReadFromJsonAsync<JsonElement>();
            Check(
                scheduled.StatusCode == HttpStatusCode.Accepted
                    && counts.GetProperty("queued").GetInt32() == 3
                    && counts.GetProperty("deferred").GetInt32() == 1
                    && counts.GetProperty("excluded").GetInt32() == 1,
                "range replay counts eligible, deferred and erased days on every request"
            );
        }
        Check(
            await sql.ExecuteScalarAsync<bool>(
                """
                SELECT s.paused AND s.next_run='infinity' AND s.backfill_day=@today::date+1
                    AND count(j.day)=4 AND count(*) FILTER(WHERE j.due_at<=now())=3
                    AND count(*) FILTER(WHERE j.day=@today AND j.due_at='infinity' AND j.last_error IS NOT NULL)=1
                    AND count(*) FILTER(WHERE j.day=@today::date-1)=0
                FROM sources s JOIN sync_jobs j ON j.source_id=s.id WHERE s.id=@id GROUP BY s.id
                """,
                new { id = catchup, today }
            ),
            "range replay preserves backoff, pause, cursor and erasures while requeuing finished days"
        );
        foreach (
            var (from, to) in new[]
            {
                (today.AddDays(-366), today),
                (today, today.AddDays(1)),
                (today, today.AddDays(-1)),
            }
        )
        {
            using var invalidRange = await http.PostAsJsonAsync(
                syncPath,
                new
                {
                    action = "sync-range",
                    from,
                    to,
                }
            );
            Check(
                invalidRange.StatusCode == HttpStatusCode.BadRequest,
                "invalid sync range is rejected"
            );
        }
        await JournalAnalysisChecks.Run(http, sql, garmin, ha);
        await FoodHeadacheChecks.Run(http, sql);
        await TrainingRecoveryChecks.Run(http, sql, db, garmin);
        await WorkoutChecks.Run(http, sql);
        await JournalPeriodChecks.Run(http);
        await IllnessAnalysisChecks.Run(http, sql, garmin, ha);
        await CorrelationChecks.Run(http, sql, garmin, ha);
        await JournalCorrelationChecks.Run(http, sql, garmin);
        await CorrelationSensitivityChecks.Run(http, sql, ha);
        await DailyChangeCorrelationChecks.Run(http, sql, ha);
        await AdjustedCorrelationChecks.Run(http, sql, ha, garmin);
        await HeadacheCorrelationChecks.Run(http, sql, garmin);
        await DailyRecoveryChecks.Run(http, sql, db, garmin, ha);
        await PeriodReportChecks.Run(http, sql, garmin, ha);
        await SeriesPatternChecks.Run(http, sql, garmin, ha);
        await SeriesExportChecks.Run(http, sql);
        await RecoveryCalendarChecks.Run(http, sql, garmin, ha);
        await MealNutritionChecks.Run(http);
        await AnomalyChecks.Run(http, sql, garmin, ha);
        await CoverageReportChecks.Run(http, sql, ha, garmin);
        await GarminRecoveryCoverageChecks.Run(http, sql, garmin, ha);
        await GarminOxygenChecks.Run(sql, db);
        await HomeCoverageChecks.Run(http, sql, ha, garmin);
        await NightSensorHistoryChecks.Run(http, sql, garmin, ha);
        await SeriesHistoryChecks.Run(http, sql, ha);
        await SourceIntervalChecks.Run(http, sql);
        await EventSearchChecks.Run(http, sql);
        await JournalTotalChecks.Run(http, sql, db);
        await ThresholdChecks.Run(http, sql, ha, garmin);
        await CaffeineSleepChecks.Run(http, sql, garmin);
        await LocationTripSearchChecks.Run(http, sql);
        if ((await http.GetAsync("/mcp")).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("HTTP MCP must be off by default.");
        await McpHttpChecks.Run(db, zone);
        await McpRawChecks.Run(http, sql);
        await PhotoDraftChecks.Run();
        await QuestionPlannerChecks.Run();
        if (Environment.GetEnvironmentVariable("LIFE_BENCHMARK") == "1")
            await Benchmark.Run(sql, http, garmin, secret, today);
        await GarminAccountChecks.Run(http, sql, keys, today);
        await DictationChecks.Run(http, sql, speechFile);
        if (!string.IsNullOrWhiteSpace(evaluationModel))
            await DutchJournalChecks.Run(http, sql, evaluationModel);
        Console.WriteLine("All checks passed.");
        checksPassed = true;
    }
    finally
    {
        if (!process.HasExited)
            process.Kill();
        await process.WaitForExitAsync();
    }
}
finally
{
    NpgsqlConnection.ClearAllPools();
    try
    {
        if (prepareRecovery && checksPassed)
        {
            // PostgreSQL refuses the rename if a database named life already exists.
            await admin.ExecuteAsync("ALTER DATABASE " + name + " RENAME TO life");
        }
    }
    finally
    {
        await admin.ExecuteAsync("DROP DATABASE IF EXISTS " + name + " WITH (FORCE)");
        keyPath.Delete(true);
    }
}
static void Check(bool success, string description)
{
    if (!success)
        throw new Exception(description);
    Console.WriteLine("OK " + description);
}
static int FreePort()
{
    using var l = new TcpListener(IPAddress.Loopback, 0);
    l.Start();
    return ((IPEndPoint)l.LocalEndpoint).Port;
}

sealed class Fixture(DateOnly day, TimeZoneInfo zone) : HttpMessageHandler, IHttpClientFactory
{
    public bool Reject;
    public HttpStatusCode? HrvProblem;
    public Func<Task>? BeforeHeartResponse;
    public int Requests;
    public int TokenRequests;
    public int HeartRequests;

    public HttpClient CreateClient(string name) => new(this, false);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage req,
        CancellationToken ct
    )
    {
        Interlocked.Increment(ref Requests);
        if (Reject)
            return new(HttpStatusCode.Unauthorized);
        var now = Database.Midnight(day, zone);
        var path = req.RequestUri!.AbsolutePath;
        if (path.Contains("personalapitoken-service")) Interlocked.Increment(ref TokenRequests);
        if (path.Contains("dailyHeartRate"))
        {
            Interlocked.Increment(ref HeartRequests);
            if (BeforeHeartResponse is { } beforeResponse) await beforeResponse();
        }
        if (HrvProblem is { } problem && path.Contains("hrv-service"))
            return new(problem);
        object response = path switch
        {
            var p when p.Contains("sleep-service") => new
            {
                dailySleepDTO = new
                {
                    sleepStartTimestampGMT = now.AddHours(-2),
                    sleepEndTimestampGMT = now.AddHours(5),
                    sleepTimeSeconds = 25200,
                    unmeasurableSleepSeconds = 0,
                    averageRespirationValue = 15.5,
                },
            },
            var p when p.Contains("hrv-service") => new
            {
                hrvSummary = new { lastNightAvg = 46 },
                hrvReadings = new[] { new { readingTimeGMT = now, hrvValue = 44 } },
            },
            var p when p.Contains("dailyHeartRate") => new { restingHeartRate = 53 },
            var p when p.Contains("activitylist-service") &&
                req.RequestUri.Query == "?start=0&limit=1&sortBy=startLocal&sortOrder=asc" =>
                new[] { new { startTimeLocal = "2012-02-29 00:15:00", startTimeGMT = "2012-02-28 23:15:00" } },
            var p when p.Contains("/history/") => new[]
            {
                new[]
                {
                    new
                    {
                        entity_id = "sensor.room",
                        state = "18",
                        last_changed = now,
                        attributes = new { unit_of_measurement = "°C" },
                    },
                    new
                    {
                        entity_id = "person.housemate",
                        state = "home",
                        last_changed = now,
                        attributes = new { unit_of_measurement = "" },
                    },
                },
            },
            _ => "synthetic-access-token",
        };
        return new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json"),
        };
    }
}
