using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Life;

internal sealed class ManualLocationVisitChecks
{
    const string Path = "location-history/manual-visits";
    static readonly long Start = DateTimeOffset.Parse("2019-10-26T23:10:00+02:00").ToUnixTimeMilliseconds();
    static readonly long End = DateTimeOffset.Parse("2019-10-27T02:20:00+01:00").ToUnixTimeMilliseconds();
    readonly ManualVisitEdit retained = new(Guid.NewGuid(), "Fixture manual overnight visit", Start, End, 52.1, 5.2);
    readonly ManualVisitEdit erased = new(Guid.NewGuid(), "Fixture manual deleted visit", Start, Start, 52.15, 5.25);
    readonly ManualVisitEdit moved = new(Guid.NewGuid(), "Fixture manual moved visit", Start, Start, 52.2, 5.3);

    static async Task<ManualLocationVisit> Save(HttpClient owner, ManualVisitEdit edit) =>
        (await (await owner.PostAsJsonAsync(Path, edit)).EnsureSuccessStatusCode().Content
            .ReadFromJsonAsync<ManualLocationVisit>())!;

    static async Task<HttpStatusCode> Delete(HttpClient owner, Guid id, Guid? revision)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, Path + "/" + id);
        if (revision.HasValue) request.Headers.IfMatch.ParseAdd($"\"{revision}\"");
        return (await owner.SendAsync(request)).StatusCode;
    }

    static async Task<ManualLocationVisit[]> Day(HttpClient owner, string day, Guid? focus = null)
    {
        var result = await owner.GetFromJsonAsync<JsonElement>(
            "location-history/day?day=" + day + (focus.HasValue ? $"&visit=manual-{focus:N}" : ""));
        return result.GetProperty("manualVisits").Deserialize<ManualLocationVisit[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    internal async Task Seed(HttpClient owner)
    {
        var first = await Save(owner, retained);
        var update = retained with { Revision = first.Revision, Latitude = 52.3 };
        var last = await Save(owner, update);
        if (last == first || first.RecordedAt != last.RecordedAt || last.Latitude != update.Latitude ||
            await Save(owner, update) != last ||
            (await owner.PostAsJsonAsync(Path, retained with { Revision = first.Revision })).StatusCode != HttpStatusCode.Conflict)
            throw new Exception("Manual visit corrections retain registration time and reject stale edits.");
        await Save(owner, erased);
        await Save(owner, moved);
        if (!(await Day(owner, "2019-10-26")).Contains(last) ||
            !(await Day(owner, "2019-10-27", last.Id)).Contains(last))
            throw new Exception("An overnight manual visit appears on both days, with exact times and coordinates.");
        var search = await (await owner.PostAsJsonAsync("location-history/search",
            new { term = retained.Name, from = "2019-10-27", to = "2019-10-27" })).EnsureSuccessStatusCode()
            .Content.ReadFromJsonAsync<JsonElement>();
        var hit = search.GetProperty("visits").EnumerateArray().Single();
        if (hit.GetProperty("id").GetString() != $"manual-{retained.Id:N}" || hit.GetProperty("day").GetString() != "2019-10-27")
            throw new Exception("An overnight manual place can be opened from either day.");
        var calendar = await owner.GetFromJsonAsync<JsonElement>("location-history/month?month=2019-10-01");
        if (calendar.GetProperty("days").EnumerateArray().Count(day => day.GetProperty("manual").GetBoolean()) != 2)
            throw new Exception("The month marks both local dates of an overnight manual visit.");
        var firstDay = await owner.GetFromJsonAsync<LocationTimelineDay>("location-history/day?day=2019-10-26");
        var secondDay = await owner.GetFromJsonAsync<LocationTimelineDay>("location-history/day?day=2019-10-27");
        if (firstDay?.Navigation?.Next != new DateOnly(2019, 10, 27) || secondDay?.Navigation?.Previous != new DateOnly(2019, 10, 26))
            throw new Exception("Day navigation includes both dates of a manual visit spanning midnight and the clock change.");
    }

    internal async Task Erase(HttpClient owner)
    {
        var original = (await Day(owner, "2019-10-26")).Single(visit => visit.Id == moved.Id);
        var next = DateTimeOffset.Parse("2002-05-01T10:00:00Z").ToUnixTimeMilliseconds();
        await Save(owner, moved with { Revision = original.Revision, StartMs = next, EndMs = next });
        (await owner.PostAsJsonAsync("routes/erase", new RoutePeriod(new(2002, 5, 1), new(2002, 5, 1))))
            .EnsureSuccessStatusCode();
        var current = (await Day(owner, "2019-10-26")).Single(visit => visit.Id == erased.Id);
        if (await Delete(owner, erased.Id, null) != (HttpStatusCode)428 ||
            await Delete(owner, erased.Id, Guid.NewGuid()) != HttpStatusCode.PreconditionFailed ||
            await Delete(owner, erased.Id, current.Revision) != HttpStatusCode.NoContent ||
            (await owner.PostAsJsonAsync(Path, erased)).StatusCode != HttpStatusCode.Gone ||
            (await owner.PostAsJsonAsync(Path, moved with { Id = Guid.NewGuid(), StartMs = next, EndMs = next })).StatusCode != HttpStatusCode.Conflict)
            throw new Exception("Manual visit erasures prevent both stale deletion and later recreation.");
    }

    internal async Task VerifyRestored(HttpClient owner)
    {
        var restored = (await Day(owner, "2019-10-26")).Single();
        if (restored.Id != retained.Id || restored.Latitude != 52.3 ||
            (await owner.PostAsJsonAsync(Path, moved)).StatusCode != HttpStatusCode.Gone)
            throw new Exception("An earlier archive restores retained visits and honors both kinds of newer erasure.");
        Console.WriteLine("OK manual visits across midnight, search, revisions and deletion after portable restore");
    }

    internal static async Task CheckPhone(HttpClient owner, HttpClient phone, Guid deviceId)
    {
        const string mobilePath = "/api/mobile/v1/" + Path;
        const string mobileDay = "/api/mobile/v1/location-history/day?day=2019-10-26";
        var management = $"mobile-devices/{deviceId}/";
        var visit = new ManualVisitEdit(Guid.NewGuid(), "Fixture phone manual visit", Start, End, 52.1, 5.2);
        async Task<HttpStatusCode> Permission(string setting, bool enabled) =>
            (await owner.PutAsJsonAsync(management + setting, new LocationHistoryAccess(enabled))).StatusCode;

        if (await Permission("location-manual-edit", true) != HttpStatusCode.Conflict ||
            (await phone.PostAsJsonAsync(mobilePath, visit)).StatusCode != HttpStatusCode.Forbidden ||
            await Permission("location-history", true) != HttpStatusCode.NoContent ||
            await Permission("location-correction-edit", true) != HttpStatusCode.NoContent ||
            (await phone.PostAsJsonAsync(mobilePath, visit)).StatusCode != HttpStatusCode.Forbidden ||
            (await phone.GetFromJsonAsync<LocationTimelineDay>(mobileDay))!.CanManageManualVisits ||
            await Permission("location-manual-edit", true) != HttpStatusCode.NoContent)
            throw new Exception("Only an explicit manual visit grant allows a paired device to write.");

        await ManualLocationTripChecks.CheckPhone(owner, phone);

        var created = (await (await phone.PostAsJsonAsync(mobilePath, visit))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ManualLocationVisit>())!;
        var edited = (await (await phone.PostAsJsonAsync(mobilePath, visit with
            { Name = "Fixture revised phone visit", Revision = created.Revision }))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ManualLocationVisit>())!;
        async Task<HttpStatusCode> Erase(Guid revision)
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, mobilePath + "/" + visit.Id);
            request.Headers.IfMatch.ParseAdd($"\"{revision}\"");
            return (await phone.SendAsync(request)).StatusCode;
        }

        if (!(await phone.GetFromJsonAsync<LocationTimelineDay>(mobileDay))!.CanManageManualVisits ||
            !(await Day(owner, "2019-10-26", visit.Id)).Contains(edited) ||
            await Erase(created.Revision) != HttpStatusCode.PreconditionFailed ||
            await Permission("location-history", false) != HttpStatusCode.NoContent ||
            await Erase(edited.Revision) != HttpStatusCode.Forbidden ||
            await Permission("location-history", true) != HttpStatusCode.NoContent ||
            (await phone.GetFromJsonAsync<LocationTimelineDay>(mobileDay))!.CanManageManualVisits ||
            await Erase(edited.Revision) != HttpStatusCode.Forbidden ||
            await Permission("location-manual-edit", true) != HttpStatusCode.NoContent ||
            await Erase(edited.Revision) != HttpStatusCode.NoContent ||
            (await Day(owner, "2019-10-26")).Any(row => row.Id == visit.Id) ||
            await Permission("location-history", false) != HttpStatusCode.NoContent)
            throw new Exception("Phone changes share revisions and erasures with the owner, and read revocation clears the write grant.");
        Console.WriteLine("OK phone manual visit permission, shared edits, stale erasure and revocation");
    }
}
