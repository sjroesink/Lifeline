using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Dapper;
using Life;
using Npgsql;

static class MobileDeviceChecks
{
    public static async Task Run(HttpClient owner, NpgsqlConnection sql)
    {
        using var phone = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = owner.BaseAddress };
        phone.DefaultRequestHeaders.Add("X-Life-Request", "1");
        const string pair = "/api/mobile/v1/pair";
        const string upload = "/api/mobile/v1/entries";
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
        phone.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", device.Token);
        const string customKey = "mobile_test_rating";
        foreach (var version in new[] { 1, 2 })
        {
            var type = new EntryType(customKey, "Synthetic rating", [new Field("rating", "Rating", "scale", true, 1, 5)], version);
            (await owner.PostAsJsonAsync("entry-types", type)).EnsureSuccessStatusCode();
        }
        const string definitions = "/api/mobile/v1/entry-types";
        var catalog = await phone.GetFromJsonAsync<System.Text.Json.JsonElement>(definitions);
        var coffee = catalog.GetProperty("types").EnumerateArray().Single(t => t.String("key") == "coffee");
        var current = catalog.GetProperty("types").EnumerateArray().Single(t => t.String("key") == customKey);
        Expect(current.GetProperty("version").GetInt32() == 2, "New favorites use the latest custom definition.");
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
        var devices = await owner.GetFromJsonAsync<List<PairedDevice>>("mobile-devices");
        Expect(devices!.Single().Id == device.Id, "The owner can identify the paired phone.");
        (await owner.DeleteAsync("mobile-devices/" + device.Id)).EnsureSuccessStatusCode();
        Expect((await phone.GetAsync(definitions)).StatusCode == HttpStatusCode.Unauthorized,
            "Revoked devices cannot fetch the journal definitions.");
        Expect((await phone.PostAsJsonAsync(upload, entry)).StatusCode == HttpStatusCode.Unauthorized,
            "Revoked credentials cannot submit entries.");
        await sql.ExecuteAsync("DELETE FROM entries WHERE id=@id", new { entry.id });
        await sql.ExecuteAsync("DELETE FROM entries WHERE id=@id", new { oldFavorite.id });
        await sql.ExecuteAsync("DELETE FROM entry_types WHERE key=@customKey", new { customKey });
    }
}
