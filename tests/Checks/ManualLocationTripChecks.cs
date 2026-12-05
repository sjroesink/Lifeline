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

    static async Task<ManualLocationTrip> Save(HttpClient owner, ManualTripEdit edit)
    {
        using var response = await owner.PostAsJsonAsync(Path, edit);
        return (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ManualLocationTrip>())!;
    }

    static async Task<HttpStatusCode> Delete(HttpClient owner, Guid id, Guid? revision)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, Path + "/" + id);
        if (revision.HasValue) request.Headers.IfMatch.ParseAdd($"\"{revision}\"");
        using var response = await owner.SendAsync(request);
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

    internal static async Task CheckPhone(HttpClient owner, HttpClient phone)
    {
        var edit = new ManualTripEdit(Guid.NewGuid(), "Fixture mobile trip visibility", Start, End, 52.01, 5.05, 52.02, 5.06);
        var trip = await Save(owner, edit);
        const string mobile = "/api/mobile/v1/location-history/day?day=" + DayBefore;
        using var unauthorizedWrite = await phone.PostAsJsonAsync("/api/v1/" + Path, edit);
        if (unauthorizedWrite.StatusCode != HttpStatusCode.Unauthorized ||
            !(await phone.GetFromJsonAsync<LocationTimelineDay>(mobile))!.ManualTrips!.Contains(trip))
            throw new Exception("A phone with location history access can read manual trips. The owner session is required to write.");
        if (await Delete(owner, trip.Id, trip.Revision) != HttpStatusCode.NoContent)
            throw new Exception("The owner can erase the shared fixture trip.");
    }
}
