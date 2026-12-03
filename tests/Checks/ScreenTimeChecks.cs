using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class ScreenTimeChecks
{
    public static async Task Run(HttpClient owner, HttpClient phone, NpgsqlConnection sql)
    {
        const string upload = "/api/mobile/v1/screen/batch";
        const string report = "analyses/screen-before-sleep?end=2001-02-04&days=4";
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var device = MobileDevices.InstallationId(key);
        var source = Guid.NewGuid();
        await sql.ExecuteAsync("""
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,paused)
                VALUES(@source,'garmin-file','Synthetic sleep','','','',60,'2001-02-01','2001-02-01',true);
            INSERT INTO nights(source_id,day,start_at,score) VALUES
                (@source,'2001-02-01','2001-02-01T22:00Z',73),(@source,'2001-02-02','2001-02-02T22:00Z',81),
                (@source,'2001-02-03',null,50)
            """, new { source });
        var hour = DateTimeOffset.Parse("2001-02-01T21:00Z").ToUnixTimeMilliseconds();
        ScreenInterval Period(int a, int b, bool active) => new(Guid.NewGuid(), hour+a*60_000, hour+b*60_000, active);
        var start = Period(-5,15,true);
        var overlap = Period(10,25,true);
        var idle = Period(25,65,false);
        var zero = Period(1440,1500,false);
        var batch = new ScreenBatch(Guid.NewGuid(),key,[start,overlap,idle,zero]);
        static void Check(bool accepted, string message) { if (!accepted) throw new Exception(message); }
        async Task<JsonElement> Send(ScreenBatch input)
        {
            using var response = await phone.PostAsJsonAsync(upload,input);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        Check((await owner.PostAsJsonAsync(upload,batch)).StatusCode == HttpStatusCode.Unauthorized, "Screen uploads require pairing.");
        await Task.WhenAll(Send(batch),Send(batch));
        Check(await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM screen_intervals")==4, "Screen retries preserve identity.");
        var collision = await Send(batch with { Intervals = [start with { Interactive=false }] });
        Check(collision.GetProperty("conflicts")[0].GetGuid()==start.Id, "Conflicting replay preserves the original state.");
        Check((await phone.GetAsync(report)).StatusCode == HttpStatusCode.Unauthorized, "The screen report is owner-only.");
        var initial = (await owner.GetFromJsonAsync<ScreenReport>(report))!;
        Check(initial.UsableNights==2 && initial.Device==device, "A single device is selected automatically.");
        Check(initial.Nights[3].InteractiveMs==1500000 && initial.Nights[3].Score==73, "The hour clips both ends and merges overlaps.");
        Check(initial.Nights[2].InteractiveMs==0 && initial.Nights[2].CoveredMs==3600000, "A fully observed inactive hour is zero.");
        Check(initial.Nights[1].CoveredMs==null && initial.Nights[0].InteractiveMs==null, "Missing sleep times and nights have unknown coverage.");
        await Send(batch with { Intervals = [Period(15,20,false)] });
        var partial = (await owner.GetFromJsonAsync<ScreenReport>(report))!;
        Check(partial.Nights[3].InteractiveMs==null && partial.Nights[3].CoveredMs==3300000 && partial.UsableNights==1,
            "Contradictory samples leave a gap in the hour.");
        await Send(batch with { InstallationKey=Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),Intervals=[zero] });
        Check((await owner.GetFromJsonAsync<ScreenReport>(report))!.Device==null, "Overlapping phones require a device choice.");
        Check((await owner.GetFromJsonAsync<ScreenReport>(report+"&device="+device))!.UsableNights==1, "The chosen device determines coverage.");
        var other = Guid.NewGuid();
        await sql.ExecuteAsync("""
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,paused)
                VALUES(@other,'garmin-file','Second sleep file','','','',60,'2001-02-01','2001-02-01',true);
            INSERT INTO nights(source_id,day,start_at,score)
                SELECT @other,day,start_at,score FROM nights WHERE source_id=@source AND day='2001-02-02'
            """,new { source, other });
        var combined = (await owner.GetFromJsonAsync<ScreenReport>(report+"&device="+device))!;
        Check(combined.UsableNights==1 && combined.Sources.Length==2, "Identical Garmin records count once.");
        await sql.ExecuteAsync("UPDATE nights SET start_at=start_at+interval '10 minutes' WHERE source_id=@other",new { other });
        var ambiguous = (await owner.GetFromJsonAsync<ScreenReport>(report+"&device="+device))!;
        Check(ambiguous.Nights[2].Ambiguous && ambiguous.Nights[2].InteractiveMs==null && ambiguous.UsableNights==0,
            "Disagreeing Garmin timestamps require a source choice.");
        Check((await owner.GetFromJsonAsync<ScreenReport>(report+"&device="+device+"&source="+source))!.UsableNights==1,
            "Selecting the original Garmin source recovers its measured hour.");
        var erase = new RoutePeriod(new(2001,2,1),new(2001,2,1));
        (await owner.PostAsJsonAsync("screen/erase",erase)).EnsureSuccessStatusCode();
        var replay = await Send(batch);
        Check(replay.GetProperty("erased").GetArrayLength()==3, "Server erasure survives replay.");
        await Send(batch with { Intervals = [Period(2880,2881,true)] });
        await sql.ExecuteAsync("DELETE FROM sources WHERE id IN (@source,@other)",new { source, other });
    }
}
