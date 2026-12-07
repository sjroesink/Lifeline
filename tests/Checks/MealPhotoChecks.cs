using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

sealed class MealPhotoChecks
{
    readonly Guid keep = Guid.NewGuid(),
        erase = Guid.NewGuid();
    readonly MealPixels original = new(2, 1, [1, 2, 3, 4, 5, 6]);
    readonly MealPixels replacement = new(1, 1, [17, 23, 29]);

    EntryInput Meal(Guid id, MealPixels? photo = null, bool remove = false) =>
        new(
            id,
            "meal",
            1,
            DateTimeOffset.Parse("2010-03-02T13:00:00Z"),
            DateTimeOffset.Parse("2010-03-02T13:05:00Z"),
            "UTC",
            JsonSerializer.SerializeToElement(
                new { name = "Fixture meal", moment = JournalLabels.Get("Lunch") }
            ),
            photo,
            remove
        );

    static Task<HttpResponseMessage> Patch(HttpClient http, EntryInput entry, int version)
    {
        var req = new HttpRequestMessage(HttpMethod.Patch, "entries/" + entry.Id)
        {
            Content = JsonContent.Create(entry),
        };
        req.Headers.IfMatch.ParseAdd($"\"{version}\"");
        return http.SendAsync(req);
    }

    static string PathFor(Guid entry) => $"entries/{entry}/photo";

    internal async Task Seed(HttpClient http)
    {
        async Task<HttpStatusCode> Receipt(EntryInput entry)
        {
            using var response = await http.PostAsJsonAsync($"entries/{entry.Id}/receipt", entry);
            return response.StatusCode;
        }
        if (await Receipt(Meal(keep, original)) != HttpStatusCode.PreconditionFailed)
            throw new Exception("An unreceived entry must not have a receipt.");
        foreach (var id in new[] { keep, erase })
            (await http.PostAsJsonAsync("entries", Meal(id, original))).EnsureSuccessStatusCode();
        if (
            await Receipt(Meal(keep, original)) != HttpStatusCode.OK
            || await Receipt(Meal(keep, replacement)) != HttpStatusCode.PreconditionFailed
        )
            throw new Exception(
                "Only the exact first version, including pixels, may acknowledge an open local edit."
            );
        (await http.PostAsJsonAsync("entries", Meal(keep, original))).EnsureSuccessStatusCode();
        if (
            (await http.PostAsJsonAsync("entries", Meal(keep, replacement))).StatusCode
            != HttpStatusCode.Conflict
        )
            throw new Exception("Offline replay must bind the attachment to the original entry.");
        using var anonymous = new HttpClient { BaseAddress = http.BaseAddress };
        if ((await anonymous.GetAsync(PathFor(keep))).StatusCode != HttpStatusCode.Unauthorized)
            throw new Exception("A photo requires an owner session.");
        (await Patch(http, Meal(keep), 1)).EnsureSuccessStatusCode();
        if (await Receipt(Meal(keep, original)) != HttpStatusCode.PreconditionFailed)
            throw new Exception(
                "A stale local copy must not authorize changes to a newer server revision."
            );
        if (
            !(await http.GetByteArrayAsync(PathFor(keep))).SequenceEqual(
                MealPhotos.Encode(original)
            )
        )
            throw new Exception("Editing meal text must preserve its photo.");
        (await Patch(http, Meal(keep, replacement), 2)).EnsureSuccessStatusCode();
        if (
            (await Patch(http, Meal(keep, remove: true), 2)).StatusCode
            != HttpStatusCode.PreconditionFailed
        )
            throw new Exception("A stale editor must not remove the replacement.");
        (await http.PostAsJsonAsync("entries", Meal(keep, original))).EnsureSuccessStatusCode();
        var image = await http.GetByteArrayAsync(PathFor(keep));
        if (image.Length != 58 || !image.AsSpan(54).SequenceEqual(new byte[] { 29, 23, 17, 0 }))
            throw new Exception("A replay must preserve the newer picture and its exact pixels.");
        var rows = await http.GetFromJsonAsync<JsonElement>("entries?day=2010-03-02");
        if (
            rows.EnumerateArray()
                .Any(e =>
                    !e.GetProperty("hasPhoto").GetBoolean()
                    || e.TryGetProperty("photo", out _)
                    || e.TryGetProperty("image", out _)
                )
        )
            throw new Exception("The timeline should carry only an attachment flag.");
    }

    internal async Task Remove(HttpClient http)
    {
        (await Patch(http, Meal(erase, remove: true), 1)).EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("entries", Meal(erase, original))).EnsureSuccessStatusCode();
        if ((await http.GetAsync(PathFor(erase))).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("Replaying the create must not resurrect the photo.");
    }

    internal static async Task RejectCorruptArchive(
        byte[] archive,
        HttpClient http,
        NpgsqlConnection sql
    )
    {
        using var file = new MemoryStream();
        file.Write(archive);
        file.Position = 0;
        using (var zip = new ZipArchive(file, ZipArchiveMode.Update, true))
        {
            var sample = zip.Entries.First(e =>
                e.FullName.StartsWith("photos/", StringComparison.Ordinal)
            );
            using var stream = sample.Open();
            stream.Position = 54;
            stream.WriteByte(251);
        }
        using var bad = new ByteArrayContent(file.ToArray());
        bad.Headers.ContentType = new("application/zip");
        if (
            (await http.PostAsync("archive/import", bad)).StatusCode != HttpStatusCode.BadRequest
            || await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM entries") != 0
        )
            throw new Exception("An invalid photo checksum must roll back the entire archive.");
    }

    internal static Task ResetArchiveTarget(NpgsqlConnection sql) => sql.ExecuteAsync("""
        TRUNCATE garmin_account,home_account,sources,entries,analysis_experiments,route_points,screen_intervals,google_timeline_records,manual_location_visits,manual_location_trips CASCADE;
        DELETE FROM entry_types WHERE NOT (key=ANY(@keys));
        """, new { keys = Catalog.Builtins.Select(type => type.Key).ToArray() });

    internal static async Task CheckEarlierFormats(
        byte[] archive,
        HttpClient http,
        NpgsqlConnection sql
    )
    {
        for (var version = 18; version >= 1; version--)
        {
            var format = version == 1 ? "daglicht-csv-1" : $"lifeline-csv-{version}";
            var supportsPhotos = version >= 3;
            using var file = new MemoryStream();
            file.Write(archive);
            file.Position = 0;
            using (var zip = new ZipArchive(file, ZipArchiveMode.Update, true))
            {
                System.Text.Json.Nodes.JsonObject manifestData;
                using (var existing = zip.GetEntry("manifest.json")!.Open())
                    manifestData = System.Text.Json.Nodes.JsonNode.Parse(existing)!.AsObject();
                manifestData["format"] = format;
                manifestData.Remove("journal");
                foreach (var e in zip.Entries.ToArray())
                    if (
                        e.FullName is "manifest.json" or JournalExport.ArchiveEntry
                        || (version < 16 && e.FullName == "erased_google_timeline_records.csv")
                        || (version < 17 && e.FullName is ("manual_location_trips.csv" or "erased_manual_trips.csv"))
                        || (version < 15 && e.FullName is ("manual_location_visits.csv" or "erased_manual_visits.csv"))
                        || (version < 12 && e.FullName == "location_trip_modes.csv")
                        || (version < 11 && e.FullName == "location_visit_names.csv")
                        || (version < 10 && e.FullName == "google_timeline_evidence.csv")
                        || (version < 9 && e.FullName == "google_timeline_records.csv")
                        || (version < 8 && e.FullName == "night_corrections.csv")
                        || (version < 7 && e.FullName == "home_entity_periods.csv")
                        || (version < 6 && e.FullName == "home_attributes.csv")
                        || (version < 5 && e.FullName is ("erased_screen_periods.csv" or "screen_intervals.csv"))
                        || (version < 4 && e.FullName is ("erased_route_periods.csv" or "route_points.csv"))
                        || (!supportsPhotos && (e.FullName.StartsWith("photos/", StringComparison.Ordinal) || e.FullName == "erased_photos.csv"))
                        || (
                            version == 1
                            && e.FullName
                                is (
                                    "experiment_protocols.csv"
                                    or "experiment_days.csv"
                                    or "erased_experiments.csv"
                                )
                        )
                    )
                        e.Delete();
                if (version is >= 11 and < 18)
                {
                    // Visit names cannot contain line breaks. Columns introduced after version 12 follow the time fields.
                    const string visits = "location_visit_names.csv";
                    var positions = zip.GetEntry(visits)!;
                    string[] lines;
                    using (var reader = new StreamReader(positions.Open()))
                        lines = (await reader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    positions.Delete();
                    await using var writer = new StreamWriter(zip.CreateEntry(visits).Open());
                    foreach (var source in lines)
                    {
                        var line = source.TrimEnd('\r');
                        var newerColumns = 1 + (version < 14 ? 1 : 0) + (version < 13 ? 2 : 0) + (version < 12 ? 2 : 0);
                        for (var removed = 0; removed < newerColumns; removed++)
                            line = line[..line.LastIndexOf(',')];
                        await writer.WriteLineAsync(line);
                    }
                }
                await using var manifest = zip.CreateEntry("manifest.json").Open();
                await JsonSerializer.SerializeAsync(manifest, manifestData);
            }
            using var data = new ByteArrayContent(file.ToArray());
            data.Headers.ContentType = new("application/zip");
            using var imported = await http.PostAsync("archive/import", data);
            if (!imported.IsSuccessStatusCode)
                throw new Exception($"Archive version {version} failed: {await imported.Content.ReadAsStringAsync()}");
            if (
                await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM entries") == 0
                || (await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM meal_photos") > 0) != supportsPhotos
            )
                throw new Exception(
                    "Earlier archive formats must restore entries and their supported attachments."
                );
            if (version >= 11 && !await sql.ExecuteScalarAsync<bool>("""
                SELECT EXISTS(SELECT FROM location_visit_names WHERE name='Fixture retained alias'
                    AND (arrival_ms IS NOT NULL)=@hasTimes AND (corrected_latitude IS NOT NULL)=@hasPosition
                    AND reuse_name=@reuse AND reuse_radius_meters=@radius)
                """, new { hasTimes = version >= 12, hasPosition = version >= 13, reuse = version >= 14, radius = version >= 18 ? 190 : 100 }))
                throw new Exception($"Archive version {version} must restore its supported visit changes.");
            await ResetArchiveTarget(sql);
        }
    }

    internal async Task AfterRestore(HttpClient http)
    {
        if (
            !(await http.GetByteArrayAsync(PathFor(keep))).SequenceEqual(
                MealPhotos.Encode(replacement)
            )
            || (await http.GetAsync(PathFor(erase))).StatusCode != HttpStatusCode.NotFound
        )
            throw new Exception(
                "Portable restore must retain current pixels and honor subsequent photo erasures."
            );
        using var delete = new HttpRequestMessage(HttpMethod.Delete, "entries/" + keep);
        delete.Headers.IfMatch.ParseAdd("\"3\"");
        (await http.SendAsync(delete)).EnsureSuccessStatusCode();
        if ((await http.GetAsync(PathFor(keep))).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("Erasing a meal must erase its photo.");
        Console.WriteLine(
            "OK meal photos are private, atomic, replay-safe, versioned on correction, hash-verified on import and erased on restore"
        );
    }
}
