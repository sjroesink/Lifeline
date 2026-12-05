using System.Net;
using System.Net.Http.Json;
using Life;

internal sealed class ManualLocationTripChecks
{
    const string Path = "location-history/manual-trips";
    const string DayBefore = "2017-10-28";
    const string DayAfter = "2017-10-29";
    static readonly long Start = DateTimeOffset.Parse("2017-10-28T23:40:00+02:00").ToUnixTimeMilliseconds();
    static readonly long End = DateTimeOffset.Parse("2017-10-29T02:10:00+01:00").ToUnixTimeMilliseconds();
    readonly ManualTripEdit retained = new(Guid.NewGuid(), "Fixture overnight trip", Start, End, 52.1, 5.2, 52.15, 5.3, "IN_TRAIN");
    readonly ManualTripEdit erased = new(Guid.NewGuid(), "Fixture deleted trip", Start, End, 52.1, 5.2, 52.15, 5.3);
    readonly ManualTripEdit moved = new(Guid.NewGuid(), "Fixture moved trip", Start, End, 52.1, 5.2, 52.15, 5.3);

    static async Task<ManualLocationTrip> Save(HttpClient client, ManualTripEdit edit, string path = Path)
    {
        using var response = await client.PostAsJsonAsync(path, edit);
        return (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ManualLocationTrip>())!;
    }

    static async Task<HttpStatusCode> Delete(HttpClient client, Guid id, Guid? revision, string path = Path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, path + "/" + id);
        if (revision.HasValue) request.Headers.IfMatch.ParseAdd($"\"{revision}\"");
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    static async Task<LocationTimelineDay> Day(HttpClient client, string day, Guid? focus = null) =>
        (await client.GetFromJsonAsync<LocationTimelineDay>(
            "location-history/day?day=" + day + (focus.HasValue ? $"&visit=manual-trip-{focus:N}" : "")))!;

    internal async Task Seed(HttpClient owner)
    {
        var first = await Save(owner, retained);
        var newEdit = retained with { Revision = first.Revision, Mode = "IN_BUS" };
        var edited = await Save(owner, newEdit);
        if (edited.Revision == first.Revision || edited.RecordedAt != first.RecordedAt || edited.Mode != "IN_BUS" ||
            await Save(owner, newEdit) != edited ||
            (await owner.PostAsJsonAsync(Path, retained with { Revision = first.Revision })).StatusCode != HttpStatusCode.Conflict)
            throw new Exception("Trip edits preserve registration time, support exact retries and require a current revision.");
        if ((await owner.PostAsJsonAsync(Path, retained with { EndMs = Start })).StatusCode != HttpStatusCode.BadRequest ||
            (await owner.PostAsJsonAsync(Path, retained with { Mode = "INVALID" })).StatusCode != HttpStatusCode.BadRequest ||
            (await owner.PostAsJsonAsync(Path, new { retained.Id, retained.Name, retained.StartMs, retained.EndMs,
                retained.Latitude, retained.Longitude, retained.EndLatitude })).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Trips require two complete coordinates, ordered times and a known mode when supplied.");

        await Save(owner, erased);
        await Save(owner, moved);
        var before = await Day(owner, DayBefore);
        var after = await Day(owner, DayAfter, edited.Id);
        if (!before.ManualTrips!.Contains(edited) || after.ManualTrips!.First() != edited ||
            before.Navigation?.Next != new DateOnly(2017, 10, 29) || after.Navigation?.Previous != new DateOnly(2017, 10, 28) ||
            before.Hours?.Count(hour => hour.Manual) != 1 || after.Hours?.Count(hour => hour.Manual) != 4)
            throw new Exception("Manual trips span local midnight and repeated hours, with focus retained and both endpoints.");
    }

    internal async Task Erase(HttpClient owner)
    {
        var original = (await Day(owner, DayBefore)).ManualTrips!.Single(trip => trip.Id == moved.Id);
        var next = DateTimeOffset.Parse("2002-05-04T22:30:00Z").ToUnixTimeMilliseconds();
        await Save(owner, moved with { Revision = original.Revision, StartMs = next, EndMs = next + 7200000 });
        (await owner.PostAsJsonAsync("routes/erase", new RoutePeriod(new(2002, 5, 5), new(2002, 5, 5))))
            .EnsureSuccessStatusCode();
        var current = (await Day(owner, DayBefore)).ManualTrips!.Single(trip => trip.Id == erased.Id);
        if (await Delete(owner, erased.Id, null) != (HttpStatusCode)428 ||
            await Delete(owner, erased.Id, Guid.NewGuid()) != HttpStatusCode.PreconditionFailed ||
            await Delete(owner, erased.Id, current.Revision) != HttpStatusCode.NoContent ||
            (await owner.PostAsJsonAsync(Path, erased)).StatusCode != HttpStatusCode.Gone ||
            (await owner.PostAsJsonAsync(Path, moved with { Id = Guid.NewGuid(), StartMs = next, EndMs = next + 1000 }))
                .StatusCode != HttpStatusCode.Conflict)
            throw new Exception("Trip erasure requires the current revision, prevents recreation and excludes the erased period.");
    }

    internal async Task VerifyRestored(HttpClient owner)
    {
        var restored = (await Day(owner, DayBefore)).ManualTrips!.Single();
        if (restored.Id != retained.Id || restored.EndLatitude != retained.EndLatitude || restored.Mode != "IN_BUS" ||
            (await owner.PostAsJsonAsync(Path, moved)).StatusCode != HttpStatusCode.Gone)
            throw new Exception("Older archives honor erased trip IDs even when the erased trip had been moved to another day.");
        Console.WriteLine("OK manual trips, ordered endpoints, owner revisions, recorded hours and erasure across archive restore");
    }

    internal static async Task CheckPhone(HttpClient owner, HttpClient phone, Guid deviceId)
    {
        const string mobilePath = "/api/mobile/v1/" + Path;
        const string mobileDay = "/api/mobile/v1/location-history/day?day=" + DayBefore;
        const string mobileSearch = "/api/mobile/v1/location-history/trips/search";
        const string tripGrant = "location-manual-trip-edit";
        var edit = new ManualTripEdit(Guid.NewGuid(), "Fixture mobile trip visibility", Start, End, 52.01, 5.05, 52.02, 5.06);
        var trip = await Save(owner, edit);
        async Task<HttpStatusCode> Permission(string setting, bool enabled) =>
            (await owner.PutAsJsonAsync($"mobile-devices/{deviceId}/{setting}", new LocationHistoryAccess(enabled))).StatusCode;

        using var unauthorizedWrite = await phone.PostAsJsonAsync("/api/v1/" + Path, edit);
        var search = new TripSearchQuery(Term: edit.Name);
        if (unauthorizedWrite.StatusCode != HttpStatusCode.Unauthorized ||
            (await phone.PostAsJsonAsync(mobileSearch, search)).StatusCode != HttpStatusCode.Forbidden ||
            await Permission(tripGrant, true) != HttpStatusCode.Conflict ||
            await Permission("location-history", true) != HttpStatusCode.NoContent ||
            await Permission("location-manual-edit", true) != HttpStatusCode.NoContent ||
            (await phone.PostAsJsonAsync(mobilePath, edit)).StatusCode != HttpStatusCode.Forbidden ||
            await Delete(phone, trip.Id, trip.Revision, mobilePath) != HttpStatusCode.Forbidden)
            throw new Exception("Editing manual visits does not grant writes to manual trips.");
        var readOnly = (await phone.GetFromJsonAsync<LocationTimelineDay>(mobileDay))!;
        using var allowedSearch = await phone.PostAsJsonAsync(mobileSearch, search);
        if ((await allowedSearch.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<TripSearchPage>())?.Trips.Single().Name != trip.Name ||
            readOnly.CanManageManualTrips || !readOnly.ManualTrips!.Contains(trip) ||
            await Permission(tripGrant, true) != HttpStatusCode.NoContent ||
            !(await phone.GetFromJsonAsync<LocationTimelineDay>(mobileDay))!.CanManageManualTrips)
            throw new Exception("The mobile report advertises manual trip editing only after the owner grants it.");

        var added = await Save(phone, edit with { Id = Guid.NewGuid(), Name = "Fixture phone added trip" }, mobilePath);
        var changed = await Save(phone, edit with { Revision = trip.Revision, EndLatitude = 52.03 }, mobilePath);
        if (!(await Day(owner, DayBefore, trip.Id)).ManualTrips!.Contains(changed) ||
            await Delete(phone, trip.Id, trip.Revision, mobilePath) != HttpStatusCode.PreconditionFailed ||
            await Permission(tripGrant, false) != HttpStatusCode.NoContent ||
            await Delete(phone, trip.Id, changed.Revision, mobilePath) != HttpStatusCode.Forbidden ||
            !(await phone.GetFromJsonAsync<LocationTimelineDay>(mobileDay))!.CanManageManualVisits ||
            await Permission(tripGrant, true) != HttpStatusCode.NoContent ||
            await Permission("location-history", false) != HttpStatusCode.NoContent ||
            await Permission("location-history", true) != HttpStatusCode.NoContent ||
            (await phone.GetFromJsonAsync<LocationTimelineDay>(mobileDay))!.CanManageManualTrips ||
            await Delete(phone, trip.Id, changed.Revision, mobilePath) != HttpStatusCode.Forbidden ||
            await Permission(tripGrant, true) != HttpStatusCode.NoContent ||
            await Delete(phone, trip.Id, changed.Revision, mobilePath) != HttpStatusCode.NoContent ||
            (await Day(owner, DayBefore)).ManualTrips!.Any(t => t.Id == trip.Id) ||
            await Delete(owner, added.Id, added.Revision) != HttpStatusCode.NoContent ||
            await Permission("location-history", false) != HttpStatusCode.NoContent)
            throw new Exception("Mobile trip edits share revisions with web, reject stale erasures and require a current independent grant.");
        Console.WriteLine("OK mobile manual trip creation, shared correction and erasure with independent revocable access");
    }
}
