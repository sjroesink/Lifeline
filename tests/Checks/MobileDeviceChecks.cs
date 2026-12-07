using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Dapper;
using Life;
using Npgsql;

static class MobileDeviceChecks
{
    public static async Task Run(HttpClient owner, NpgsqlConnection sql, string mapDirectory)
    {
        using var phone = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = owner.BaseAddress };
        phone.DefaultRequestHeaders.Add("X-Life-Request", "1");
        const string pair = "/api/mobile/v1/pair";
        const string upload = "/api/mobile/v1/entries";
        const string map = "/api/mobile/v1/offline-map";
        async Task<string> NewCode()
        {
            using var response = await owner.PostAsJsonAsync("mobile-devices/pairing", new DeviceLabel("Test phone"));
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<PairingCode>())!.Code;
        }
        static void Expect(bool value, string message)
        {
            if (!value) throw new Exception(message);
        }
        var old = await NewCode();
        var expired = await NewCode();
        Expect((await phone.PostAsJsonAsync(pair, new DeviceCode(old))).StatusCode == HttpStatusCode.Unauthorized,
            "Replacing the code invalidates its predecessor.");
        await sql.ExecuteAsync("UPDATE mobile_pairing SET expires_at=now()-interval '1 minute'");
        Expect((await phone.PostAsJsonAsync(pair, new DeviceCode(expired))).StatusCode == HttpStatusCode.Unauthorized,
            "Expired codes cannot pair devices.");
        var code = new DeviceCode(await NewCode());
        var responses = await Task.WhenAll(phone.PostAsJsonAsync(pair, code), phone.PostAsJsonAsync(pair, code));
        Expect(responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized) == 1, "Pairing is single-use.");
        var device = (await responses.Single(r => r.IsSuccessStatusCode).Content.ReadFromJsonAsync<DeviceCredential>())!;
        var entry = new { id = Guid.NewGuid(), type = "coffee", typeVersion = 1, zone = "Europe/Amsterdam",
            observedAt = DateTimeOffset.UtcNow, recordedAt = DateTimeOffset.UtcNow,
            values = new { cups = 1, kind = JournalLabels.Get("Caffeinated") } };
        Expect((await phone.PostAsJsonAsync(upload, entry)).StatusCode == HttpStatusCode.Unauthorized,
            "Phone uploads require a device credential.");
        Expect((await phone.GetAsync(map)).StatusCode == HttpStatusCode.Unauthorized &&
            (await phone.GetAsync(map + ".map")).StatusCode == HttpStatusCode.Unauthorized,
            "Offline map metadata and bytes require an active pairing.");
        phone.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device.Token);
        Expect((await phone.GetAsync(map)).StatusCode == HttpStatusCode.NotFound,
            "Pairing succeeds while the operator has supplied no offline map.");
        var archive = new byte[256];
        "mapsforge binary OSM"u8.CopyTo(archive);
        var sha = Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant();
        await File.WriteAllBytesAsync(Path.Combine(mapDirectory, "android-region.map"), archive);
        await File.WriteAllTextAsync(Path.Combine(mapDirectory, "android-region.json"), """
            {"name":"Fixture region","sha256":"invalid"}
            """);
        Expect((await phone.GetAsync(map)).StatusCode == HttpStatusCode.NotFound,
            "A malformed offline map manifest is never advertised.");
        await File.WriteAllTextAsync(Path.Combine(mapDirectory, "android-region.json"),
            System.Text.Json.JsonSerializer.Serialize(new { name = "Fixture region", sha256 = sha }));
        using (var response = await phone.GetAsync(map))
            Expect(response.Headers.CacheControl?.NoStore == true &&
                await response.Content.ReadFromJsonAsync<AndroidMapRegionInfo>() == new AndroidMapRegionInfo("Fixture region", archive.Length, sha),
                "A paired phone can describe the map without the location history grant.");
        Expect((await phone.GetAsync(map + ".map")).StatusCode == HttpStatusCode.PreconditionFailed,
            "A phone selects the advertised map revision before downloading bytes.");
        using (var staleMap = new HttpRequestMessage(HttpMethod.Get, map + ".map"))
        {
            staleMap.Headers.IfMatch.ParseAdd($"\"{new string('a', 64)}\"");
            Expect((await phone.SendAsync(staleMap)).StatusCode == HttpStatusCode.PreconditionFailed,
                "A stale map description cannot download a replacement revision.");
        }
        using (var download = new HttpRequestMessage(HttpMethod.Get, map + ".map"))
        {
            download.Headers.IfMatch.ParseAdd($"\"{sha}\"");
            using var response = await phone.SendAsync(download);
            Expect(response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentLength == archive.Length &&
                response.Headers.CacheControl?.NoStore == true && (await response.Content.ReadAsByteArrayAsync()).SequenceEqual(archive),
                "The paired phone receives the original size-bound map bytes over its private connection.");
        }
        await ManualLocationVisitChecks.CheckPhone(owner, phone, device.Id);
        await ManualLocationTripChecks.CheckPhone(owner, phone, device.Id);
        await GoogleTimelineDeviceChecks.CheckPhoneImport(owner, phone, device.Id, sql);
        await RouteTrackChecks.Run(owner, phone, device.Id);
        await ScreenTimeChecks.Run(owner, phone, sql);
        const string customKey = "mobile_test_rating";
        foreach (var version in new[] { 1, 2 })
        {
            var field = new Field("rating", "Rating", "scale", true, 1, 5);
            if (version == 2) field = field with { DefaultValue = System.Text.Json.JsonSerializer.SerializeToElement(3) };
            var type = new EntryType(customKey, "Synthetic rating", [field], version);
            (await owner.PostAsJsonAsync("entry-types", type)).EnsureSuccessStatusCode();
        }
        const string definitions = "/api/mobile/v1/entry-types";
        var catalog = await phone.GetFromJsonAsync<System.Text.Json.JsonElement>(definitions);
        var coffee = catalog.GetProperty("types").EnumerateArray().Single(t => t.String("key") == "coffee");
        var current = catalog.GetProperty("types").EnumerateArray().Single(t => t.String("key") == customKey);
        var confirmations = catalog.GetProperty("types").EnumerateArray()
            .Where(t => t.GetProperty("dayConfirmation").GetBoolean())
            .Select(t => t.String("key")).Order().ToArray();
        Expect(catalog.String("zone") == "Europe/Amsterdam"
            && confirmations.SequenceEqual(new[] { "complete", "journal.food_complete", "journal.headache_free", "journal.symptom_free" }),
            "The phone can identify day confirmations and attach them to the installation time zone.");
        var meal = catalog.GetProperty("types").EnumerateArray().Single(t => t.String("key") == "meal");
        var manualEntry = new
        {
            id = Guid.NewGuid(), type = "meal", typeVersion = meal.GetProperty("version").GetInt32(), entry.zone,
            observedAt = entry.observedAt.AddDays(-2), entry.recordedAt,
            values = new
            {
                name = "Fixture meal", moment = JournalLabels.Get("Lunch"),
                ingredients = new[] { new { name = "Fixture ingredient", grams = 12.5, portionOrigin = "measured" } },
            },
        };
        (await phone.PostAsJsonAsync(upload, manualEntry)).EnsureSuccessStatusCode();
        Expect(await sql.ExecuteScalarAsync<bool>("""
            SELECT observed_at=@observedAt AND recorded_at=@recordedAt
                AND values_json->'ingredients'->0->>'portionOrigin'='measured' FROM entries WHERE id=@id
            """, manualEntry), "Native manual entry stores the original event, recording time and portion provenance.");
        Expect(current.GetProperty("version").GetInt32() == 2, "New favorites use the latest custom definition.");
        Expect(current.GetProperty("fields")[0].GetProperty("defaultValue").GetInt32() == 3,
            "Paired phones receive the typed default of the current definition.");
        var oldFavorite = new { id = Guid.NewGuid(), type = customKey, typeVersion = 1, entry.zone,
            entry.observedAt, entry.recordedAt, values = new { rating = 4 } };
        (await phone.PostAsJsonAsync(upload, oldFavorite)).EnsureSuccessStatusCode();
        Expect(coffee.GetProperty("version").GetInt32() == 1 && coffee.GetProperty("fields").EnumerateArray()
            .Single(f => f.String("key") == "kind").GetProperty("options").EnumerateArray()
            .Any(o => o.GetString() == JournalLabels.Get("Caffeinated")), "Phone templates use original versioned choices.");
        Expect((await phone.GetAsync("mobile-devices")).StatusCode == HttpStatusCode.Unauthorized,
            "A paired phone cannot access owner management.");
        foreach (var response in await Task.WhenAll(phone.PostAsJsonAsync(upload, entry), phone.PostAsJsonAsync(upload, entry)))
            response.EnsureSuccessStatusCode();
        Expect(await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM entries WHERE id=@id", new { entry.id }) == 1,
            "Replaying an offline phone upload creates exactly one journal entry.");
        const string correct = "/api/mobile/v1/entries/correct";
        var correction = new { original = entry, expectedVersion = 1, observedAt = entry.observedAt.AddHours(-2),
            values = new { cups = 2, entry.values.kind } };
        var duplicate = await Task.WhenAll(phone.PostAsJsonAsync(correct, correction), phone.PostAsJsonAsync(correct, correction));
        foreach (var reply in duplicate)
        {
            reply.EnsureSuccessStatusCode();
            Expect((await reply.Content.ReadFromJsonAsync<EntryReceipt>())!.Version == 2, "A retried correction returns the same version.");
        }
        var forged = correction with { original = entry with { values = entry.values with { cups = 5 } }, expectedVersion = 2 };
        Expect((await phone.PostAsJsonAsync(correct, forged)).StatusCode == HttpStatusCode.Conflict,
            "Knowing the entry ID alone does not grant correction access.");
        using var ownerChange = new HttpRequestMessage(HttpMethod.Patch, $"entries/{entry.id}") {
            Content = JsonContent.Create(entry with { values = entry.values with { cups = 3 } }) };
        ownerChange.Headers.TryAddWithoutValidation("If-Match", "\"2\"");
        (await owner.SendAsync(ownerChange)).EnsureSuccessStatusCode();
        foreach (var stale in new[] { correction, correction with { expectedVersion = 2 } })
            Expect((await phone.PostAsJsonAsync(correct, stale)).StatusCode == HttpStatusCode.PreconditionFailed,
                "A phone must not overwrite a newer owner correction, even when retrying after a lost response.");
        Expect(await sql.ExecuteScalarAsync<bool>("SELECT version=3 AND values_json->>'cups'='3' FROM entries WHERE id=@id",
            new { entry.id }), "The owner's latest values are intact.");
        using var erase = new HttpRequestMessage(HttpMethod.Delete, $"entries/{entry.id}");
        erase.Headers.TryAddWithoutValidation("If-Match", "\"3\"");
        (await owner.SendAsync(erase)).EnsureSuccessStatusCode();
        Expect((await phone.PostAsJsonAsync(correct, correction)).StatusCode == HttpStatusCode.Gone,
            "Replaying an erased correction cannot recreate the record.");
        const string eraseEntry = "/api/mobile/v1/entries/erase";
        var removable = entry with { id = Guid.NewGuid() };
        (await phone.PostAsJsonAsync(upload, removable)).EnsureSuccessStatusCode();
        var forgedErase = new { original = removable with { values = removable.values with { cups = 9 } }, expectedVersion = 1 };
        Expect((await phone.PostAsJsonAsync(eraseEntry, forgedErase)).StatusCode == HttpStatusCode.Conflict,
            "Knowing the entry ID alone does not grant mobile erasure access.");
        Expect((await phone.PostAsJsonAsync(eraseEntry, new { original = removable, expectedVersion = 2 })).StatusCode == HttpStatusCode.PreconditionFailed,
            "Mobile erasure requires the latest confirmed version.");
        foreach (var reply in await Task.WhenAll(
            phone.PostAsJsonAsync(eraseEntry, new { original = removable, expectedVersion = 1 }),
            phone.PostAsJsonAsync(eraseEntry, new { original = removable, expectedVersion = 1 })))
            reply.EnsureSuccessStatusCode();
        Expect(await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM entries WHERE id=@id", new { removable.id }) == 0,
            "Mobile erasure deletes the synced entry idempotently.");
        Expect((await phone.PostAsJsonAsync(upload, removable)).StatusCode == HttpStatusCode.Gone,
            "Replaying a mobile-erased entry cannot recreate the record.");
        var devices = await owner.GetFromJsonAsync<List<PairedDevice>>("mobile-devices");
        Expect(devices!.Single().Id == device.Id, "The owner can identify the paired phone.");
        (await owner.DeleteAsync("mobile-devices/" + device.Id)).EnsureSuccessStatusCode();
        Expect((await phone.GetAsync(definitions)).StatusCode == HttpStatusCode.Unauthorized,
            "Revoked devices cannot fetch the journal definitions.");
        Expect((await phone.GetAsync(map)).StatusCode == HttpStatusCode.Unauthorized &&
            (await phone.GetAsync(map + ".map")).StatusCode == HttpStatusCode.Unauthorized,
            "Revoked devices cannot request another offline map.");
        Expect((await phone.PostAsJsonAsync(upload, entry)).StatusCode == HttpStatusCode.Unauthorized,
            "Revoked credentials cannot submit entries.");
        Expect((await phone.PostAsJsonAsync("/api/mobile/v1/screen/batch",
            new ScreenBatch(Guid.NewGuid(), new string('a',64), [new(Guid.NewGuid(),10,20,true)]))).StatusCode == HttpStatusCode.Unauthorized,
            "Revoked credentials cannot submit screen intervals.");
        Expect((await phone.PostAsJsonAsync(correct, correction)).StatusCode == HttpStatusCode.Unauthorized,
            "Revoked credentials cannot submit corrections.");
        Expect((await phone.PostAsJsonAsync(eraseEntry, new { original = removable, expectedVersion = 1 })).StatusCode == HttpStatusCode.Unauthorized,
            "Revoked credentials cannot erase entries.");
        await sql.ExecuteAsync("DELETE FROM entries WHERE id=@id", new { entry.id });
        await sql.ExecuteAsync("DELETE FROM entries WHERE id=@id", new { oldFavorite.id });
        await sql.ExecuteAsync("DELETE FROM entry_types WHERE key=@customKey", new { customKey });
    }
}
