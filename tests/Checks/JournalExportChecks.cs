using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class JournalExportChecks
{
    const string Endpoint = "export/journal";

    internal static async Task Run(HttpClient api, NpgsqlConnection sql)
    {
        var (first, second, before, after, deleted, erased) =
            (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var ids = new[] { first, second, before, after, deleted, erased };
        const string type = "fixture.journal-export";
        await sql.ExecuteAsync("""
            INSERT INTO entry_types(key,version,label,fields) VALUES
                (@type,1,'Fixture v1','[{"key":"choice","kind":"select","options":["café"]}]'),
                (@type,2,'Fixture v2','[{"key":"choice","kind":"select","options":["thuis"]}]'),
                (@type,3,'Fixture unused','[]');
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,ingested_at,zone,values_json,version,original_hash,deleted)
            SELECT v.id,@type,v.type_version,v.observed_at,'2020-01-01T10:00Z','2020-01-01T11:00Z','Europe/Amsterdam',
                jsonb_build_object('choice',v.choice,'quantity',2.5),v.version,'fixture',v.deleted
            FROM (VALUES
                (@first,1,timestamptz '2005-10-30T00:30Z','café',2,false),
                (@second,2,timestamptz '2005-10-30T01:30Z','thuis',1,false),
                (@before,1,timestamptz '2005-10-29T21:59Z','before',1,false),
                (@after,2,timestamptz '2005-10-30T23:00Z','after',1,false),
                (@deleted,2,timestamptz '2005-10-30T10:00Z','deleted',1,true),
                (@erased,2,timestamptz '2005-10-30T11:00Z','erased',1,false)
            ) v(id,type_version,observed_at,choice,version,deleted);
            INSERT INTO erased_entries(id) VALUES(@erased);
            """, new { first, second, before, after, deleted, erased, type });
        try
        {
            using var anonymous = new HttpClient { BaseAddress = api.BaseAddress };
            using var denied = await anonymous.GetAsync(Endpoint);
            if (denied.StatusCode != HttpStatusCode.Unauthorized)
                throw new Exception("Journal downloads must require the owner session.");
            foreach (var query in new[] { "?from=2005-10-30", "?to=2005-10-30", "?from=2005-10-30&to=2005-10-29" })
            {
                using var invalid = await api.GetAsync(Endpoint + query);
                if (invalid.StatusCode != HttpStatusCode.BadRequest)
                    throw new Exception("A journal download must reject incomplete and reversed ranges.");
            }
            using var response = await api.GetAsync(Endpoint + "?from=2005-10-30&to=2005-10-30");
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentType?.MediaType != "application/json" || response.Headers.CacheControl?.NoStore != true
                || response.Content.Headers.ContentDisposition?.FileNameStar != "lifeline-journal-2005-10-30-2005-10-30.json")
                throw new Exception("A journal export must be a non-cacheable JSON download with a stable name.");
            var report = await response.Content.ReadFromJsonAsync<JsonElement>();
            var rows = Entries(report, type);
            var types = report.GetProperty("types").EnumerateArray().Where(row => row.GetProperty("key").GetString() == type).ToArray();
            if (report.GetProperty("format").GetString() != "lifeline-journal-1" ||
                report.GetProperty("reportingZone").GetString() != "Europe/Amsterdam" ||
                report.GetProperty("from").GetString() != "2005-10-30" || report.GetProperty("to").GetString() != "2005-10-30" ||
                !rows.Select(row => row.GetProperty("id").GetGuid()).SequenceEqual(new[] { first, second }) ||
                !types.Select(row => row.GetProperty("version").GetInt32()).SequenceEqual(new[] { 1, 2 }) ||
                types[0].GetProperty("fields")[0].GetProperty("options")[0].GetString() != "café")
                throw new Exception("The export must respect local dates, both repeated hours, erasures and referenced field versions.");
            var entry = rows[0];
            if (entry.GetProperty("typeVersion").GetInt32() != 1 || entry.GetProperty("version").GetInt32() != 2 ||
                entry.GetProperty("observedAt").GetDateTimeOffset() != DateTimeOffset.Parse("2005-10-30T00:30Z") ||
                entry.GetProperty("recordedAt").GetDateTimeOffset() != DateTimeOffset.Parse("2020-01-01T10:00Z") ||
                entry.GetProperty("ingestedAt").GetDateTimeOffset() != DateTimeOffset.Parse("2020-01-01T11:00Z") ||
                entry.GetProperty("inputMethod").GetString() != "manual" ||
                entry.GetProperty("values").GetProperty("choice").GetString() != "café" ||
                entry.GetProperty("values").GetProperty("quantity").GetDecimal() != 2.5m ||
                entry.TryGetProperty("original_hash", out _) || report.TryGetProperty("points", out _))
                throw new Exception("The journal download must keep current values and distinct timestamps without internal or measurement data.");

            var full = await api.GetFromJsonAsync<JsonElement>(Endpoint);
            if (full.GetProperty("from").ValueKind != JsonValueKind.Null ||
                !Entries(full, type).Select(row => row.GetProperty("id").GetGuid()).SequenceEqual(new[] { before, first, second, after }) ||
                full.GetProperty("types").EnumerateArray().Count(row => row.GetProperty("key").GetString() == type) != 3)
                throw new Exception("The full journal must include all active events and all versions of its field definitions.");
        }
        finally
        {
            await sql.ExecuteAsync("""
                DELETE FROM entries WHERE id=ANY(@ids);
                DELETE FROM erased_entries WHERE id=@erased;
                DELETE FROM entry_types WHERE key=@type;
                """, new { ids, erased, type });
        }
        Console.WriteLine("OK owner journal JSON export, filtered DST days, preserved choices, type versions, and erased entries");
    }

    internal static async Task CheckArchive(byte[] archive, HttpClient api)
    {
        using var zip = new ZipArchive(new MemoryStream(archive));
        await using var manifestStream = zip.GetEntry("manifest.json")!.Open();
        using var manifest = await JsonDocument.ParseAsync(manifestStream);
        if (manifest.RootElement.GetProperty("format").GetString() != "lifeline-csv-19" ||
            manifest.RootElement.GetProperty("journal").GetString() != JournalExport.ArchiveEntry)
            throw new Exception("The portable archive must advertise its readable journal file.");
        await using var journalStream = zip.GetEntry(JournalExport.ArchiveEntry)!.Open();
        using var journal = await JsonDocument.ParseAsync(journalStream);
        var full = await api.GetFromJsonAsync<JsonElement>(Endpoint);
        foreach (var section in new[] { "types", "entries" })
            if (!JsonElement.DeepEquals(full.GetProperty(section), journal.RootElement.GetProperty(section)))
                throw new Exception("The journal inside the archive must match the standalone full export.");
        foreach (var photo in manifest.RootElement.GetProperty("photos").EnumerateArray())
        {
            var id = photo.GetProperty("entryId").GetGuid();
            var entry = journal.RootElement.GetProperty("entries").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == id);
            if (!entry.GetProperty("hasPhoto").GetBoolean() ||
                zip.GetEntry(MealPhotos.PathFor(photo.GetProperty("id").GetGuid())) == null)
                throw new Exception("The archive must link its separate photo files to the exported journal entries.");
        }
        Console.WriteLine("OK archive includes the standalone journal format and links separate meal photos");
    }

    static JsonElement[] Entries(JsonElement report, string type) =>
        report.GetProperty("entries").EnumerateArray().Where(row => row.GetProperty("type").GetString() == type).ToArray();
}
