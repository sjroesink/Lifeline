using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;

static class McpRawChecks
{
    const string Credentials = "mcp/raw-credentials";
    const string Read = "shares/redeem";

    internal static async Task Run(HttpClient owner, NpgsqlConnection sql)
    {
        var source = Guid.NewGuid();
        await sql.ExecuteAsync("""
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,paused,backfill_day)
            VALUES(@source,'ha','Raw fixture','','fixture-private-credential','sensor.raw_fixture',60,'2024-02-01',true,'2024-02-01');
            INSERT INTO raw_records(source_id,dataset,day,hash,payload) VALUES
                (@source,'history','2024-02-01','a','{"original":{"value":15,"label":"fixture"}}'),
                (@source,'history','2024-02-02','b',jsonb_build_object('original', repeat('é',16000))),
                (@source,'history','2024-02-03','c','{"erased":"fixture-erasure"}');
            INSERT INTO excluded_days(source_id,day) VALUES(@source,'2024-02-03');
            """, new { source });

        using var untrusted = new HttpClient { BaseAddress = owner.BaseAddress };
        untrusted.DefaultRequestHeaders.Add("X-Life-Request", "1");
        using var created = await owner.PostAsJsonAsync(Credentials, new { label = "Fixture agent", days = 30 });
        created.EnsureSuccessStatusCode();
        var secret = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        var listed = await owner.GetFromJsonAsync<JsonElement>(Credentials);
        var id = listed.EnumerateArray().Single(row => row.GetProperty("label").GetString() == "Fixture agent")
            .GetProperty("id").GetGuid();
        if (secret.Length != 64 || listed.GetRawText().Contains(secret)
            || (await owner.PostAsJsonAsync(Read, new { tool = "list_raw_datasets", arguments = new { } })).StatusCode != HttpStatusCode.Unauthorized)
            throw new Exception("Raw reads must require their own credential, which is only shown at creation.");
        untrusted.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        if ((await untrusted.PostAsJsonAsync(Credentials, new { label = "Not an owner", days = 30 })).StatusCode != HttpStatusCode.Unauthorized
            || (await untrusted.DeleteAsync($"{Credentials}/{id:D}")).StatusCode != HttpStatusCode.Unauthorized)
            throw new Exception("Raw credentials must never authorize changes or key management.");

        Task<HttpResponseMessage> Call(string name, object args) => untrusted.PostAsJsonAsync(Read, new { tool = name, arguments = args });
        async Task<JsonElement> Get(string name, object args)
        {
            using var reply = await Call(name, args);
            if (!reply.IsSuccessStatusCode)
                throw new Exception($"Raw tool {name} returned {reply.StatusCode}: {await reply.Content.ReadAsStringAsync()}");
            return await reply.Content.ReadFromJsonAsync<JsonElement>();
        }
        var catalog = await Get("list_raw_datasets", new { });
        var datasets = catalog.GetProperty("datasets").EnumerateArray().ToArray();
        if (datasets.Length < 20 || datasets.Any(row => row.GetProperty("name").GetString() is "garmin_account" or "home_account" or "mcp_raw_credentials"))
            throw new Exception("The catalog must list personal-data collections and exclude credentials.");
        foreach (var dataset in datasets)
            await Get("read_raw_rows", new { dataset = dataset.GetProperty("name").GetString(), limit = 1 });
        if ((await Get("read_raw_rows", new { dataset = "sources", limit = 100 })).GetRawText().Contains("fixture-private-credential")
            || (await Call("read_raw_rows", new { dataset = "raw_records;SELECT secret FROM sources" })).StatusCode != HttpStatusCode.BadRequest
            || (await Call("read_raw_rows", new { dataset = "points", sql = "SELECT 1" })).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Only allowlisted fields and arguments may reach raw queries.");

        const string raw = "raw_records";
        const string firstDay = "2024-02-01";
        var first = await Get("read_raw_rows", new { dataset = raw, sourceId = source, from = firstDay, limit = 1 });
        var cursor = first.GetProperty("nextCursor").GetString();
        if (first.GetProperty("rows")[0].GetProperty("value").GetProperty("payload").GetProperty("original").GetProperty("value").GetInt32() != 15
            || cursor == null
            || (await Call("read_raw_rows", new { dataset = raw, sourceId = source, from = firstDay, limit = 2, cursor })).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("A raw page must expose original values and bind its continuation to the same selection.");
        var second = await Get("read_raw_rows", new { dataset = raw, sourceId = source, from = firstDay, limit = 1, cursor });
        var row = second.GetProperty("rows")[0];
        var reference = row.GetProperty("reference").GetString();
        if (row.GetProperty("value").ValueKind != JsonValueKind.Null || reference == null
            || second.GetProperty("nextCursor").ValueKind != JsonValueKind.Null)
            throw new Exception("Large rows must have references and erased source dates must be excluded.");
        using var bytes = new MemoryStream();
        int? offset = 0;
        do
        {
            var chunk = await Get("read_raw_record", new { reference, offset });
            bytes.Write(Convert.FromBase64String(chunk.GetProperty("data").GetString()!));
            var next = chunk.GetProperty("nextOffset");
            offset = next.ValueKind == JsonValueKind.Null ? null : next.GetInt32();
        } while (offset != null);
        using var original = JsonDocument.Parse(bytes.ToArray());
        if (original.RootElement.GetProperty("payload").GetProperty("original").GetString() != new string('é', 16000))
            throw new Exception("Byte chunks must reconstruct the complete UTF-8 payload.");
        var photos = await Get("read_raw_rows", new { dataset = "meal_photos", limit = 1 });
        if (photos.GetProperty("rows").GetArrayLength() > 0)
        {
            var photo = photos.GetProperty("rows")[0];
            var chunk = await Get("read_raw_record", new { reference = photo.GetProperty("reference").GetString() });
            if (chunk.GetProperty("contentType").GetString() != "image/bmp"
                || !Encoding.ASCII.GetString(Convert.FromBase64String(chunk.GetProperty("data").GetString()!)[..2]).Equals("BM"))
                throw new Exception("A photo reference must read the stored BMP bytes.");
        }
        await sql.ExecuteAsync("UPDATE mcp_raw_credentials SET created_at=now()-interval '2 days', expires_at=now()-interval '1 day' WHERE id=@id",
            new { id });
        if ((await Call("list_raw_datasets", new { })).StatusCode != HttpStatusCode.Unauthorized)
            throw new Exception("Expired credentials must stop reading data.");
        await sql.ExecuteAsync("UPDATE mcp_raw_credentials SET expires_at=now()+interval '1 day' WHERE id=@id", new { id });
        (await owner.DeleteAsync($"{Credentials}/{id:D}")).EnsureSuccessStatusCode();
        if ((await Call("list_raw_datasets", new { })).StatusCode != HttpStatusCode.Unauthorized)
            throw new Exception("Revoked credentials must stop reading data.");
        await sql.ExecuteAsync("DELETE FROM excluded_days WHERE source_id=@source; DELETE FROM sources WHERE id=@source", new { source });
        Console.WriteLine("OK raw MCP scopes, reusable credentials, allowlisted datasets, keyset paging, byte chunks, erasure and revocation");
    }
}
