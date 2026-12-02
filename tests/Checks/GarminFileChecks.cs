using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;
using Fit = Dynastream.Fit;

static class GarminFileChecks
{
    internal static async Task Run(HttpClient http, NpgsqlConnection sql, Guid garmin)
    {
        var start = new DateTime(2024, 5, 12, 10, 0, 0, DateTimeKind.Utc);
        var session = new Fit.SessionMesg();
        session.SetStartTime(new Fit.DateTime(start));
        session.SetSport(Fit.Sport.Running);
        session.SetTotalDistance(5000);
        session.SetTotalTimerTime(1500);
        var activity = Encode(Fit.File.Activity, session);
        var monitoring = new Fit.MonitoringMesg();
        monitoring.SetTimestamp(new Fit.DateTime(start));
        monitoring.SetHeartRate(62);
        var abbreviated = new Fit.MonitoringMesg();
        abbreviated.SetTimestamp16(
            (ushort)(new Fit.DateTime(start.AddMinutes(1)).GetTimeStamp() & 65535)
        );
        abbreviated.SetHeartRate(63);
        var wellness = Encode(Fit.File.MonitoringB, monitoring, abbreviated);
        var uploaded = Zip(("activity.fit", activity), ("repeat.fit", activity));
        var input = Zip(
            ("DI_CONNECT/DI-Connect-Fitness-Uploaded-Files/part.zip", uploaded),
            ("wellness.fit", wellness),
            ("profile.json", "{}"u8.ToArray()),
            ("truncated.fit", activity[..20])
        );
        async Task<JsonElement> Send(string operation, string? digest = null)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "garmin-files/" + operation
            );
            request.Content = new ByteArrayContent(input);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            if (digest != null)
                request.Headers.IfMatch.Add(new EntityTagHeaderValue("\"" + digest + "\""));
            using var response = await http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                throw new Exception(
                    "FIT request returned "
                        + response.StatusCode
                        + " "
                        + await response.Content.ReadAsStringAsync()
                );
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var preview = await Send("preview");
        void Check(bool success, string label)
        {
            if (!success)
                throw new Exception(label);
            Console.WriteLine("OK " + label);
        }
        Check(
            preview.GetProperty("recognized").GetInt32() == 2
                && preview.GetProperty("invalid").GetInt32() == 1
                && preview.GetProperty("unsupported").GetInt32() == 1
                && preview.GetProperty("duplicates").GetInt32() == 1,
            "nested Garmin ZIP preview distinguishes usable, duplicate, invalid and unrelated files"
        );
        Check(
            await sql.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM sources WHERE kind='garmin-file'"
            ) == 0,
            "preview has no persistent effects"
        );
        var digest = preview.GetProperty("digest").GetString()!;
        await Send("import", digest);
        var replay = await Send("import", digest);
        Check(
            replay.GetProperty("eligibleDays").GetInt32() == 0,
            "repeated FIT import adds no records"
        );
        Check(
            await sql.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM points WHERE dataset='fit-v1' AND metric='heart.sample' AND value IN (62,63)"
            ) == 2,
            "FIT wellness resolves abbreviated timestamps"
        );
        await sql.ExecuteAsync(
            """
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
            (@garmin,'activities','2024-05-12','activity',@start,null,'Synthetic run',''),
            (@garmin,'activities','2024-05-12','activity.distance',@start,5000,null,'m'),
            (@garmin,'activities','2024-05-12','activity.duration',@start,1500,null,'s')
            """,
            new { garmin, start }
        );
        async Task<JsonElement[]> Activities() =>
            await http.GetFromJsonAsync<JsonElement[]>("activities?day=2024-05-12") ?? [];
        var matches = await Activities();
        Check(
            matches.Length == 1 && matches[0].GetProperty("overlap").GetString() == "matched",
            "matching API and FIT workout appears once"
        );
        await sql.ExecuteAsync(
            "UPDATE points SET value=7500 WHERE source_id=@garmin AND metric='activity.distance' AND observed_at=@start",
            new { garmin, start }
        );
        var uncertain = await Activities();
        Check(
            uncertain.Length == 2
                && uncertain.All(a => a.GetProperty("overlap").GetString() == "review"),
            "conflicting sessions remain visible for review"
        );
        (
            await http.PostAsJsonAsync(
                "deletions",
                new { id = GarminFiles.SourceId, day = "2024-05-12" }
            )
        ).EnsureSuccessStatusCode();
        var excluded = await Send("import", digest);
        Check(
            excluded.GetProperty("excludedDays").GetInt32() == 2
                && excluded.GetProperty("eligibleDays").GetInt32() == 0,
            "deleted FIT day stays excluded on replay"
        );
    }

    static byte[] Encode(Fit.File type, params Fit.Mesg[] messages)
    {
        using var buffer = new MemoryStream();
        var encoder = new Fit.Encode(Fit.ProtocolVersion.V20);
        encoder.Open(buffer);
        var id = new Fit.FileIdMesg();
        id.SetType(type);
        encoder.Write(id);
        foreach (var message in messages)
            encoder.Write(message);
        encoder.Close();
        return buffer.ToArray();
    }

    static byte[] Zip(params (string Name, byte[] Content)[] files)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            foreach (var file in files)
            {
                using var entry = archive.CreateEntry(file.Name).Open();
                entry.Write(file.Content);
            }
        return buffer.ToArray();
    }
}
