using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using ModelContextProtocol.Protocol;
using Npgsql;

namespace Life;

sealed class McpRawData(NpgsqlDataSource db, TimeZoneInfo zone, IDataProtectionProvider protection)
{
    internal const string OAuthScope = "lifeline.raw";
    const string ListTool = "list_raw_datasets", RowsTool = "read_raw_rows", RecordTool = "read_raw_record";
    const int InlineBytes = 12000, PageBytes = 48000, ChunkBytes = 24000;
    enum Clock { Date, Timestamp, Milliseconds }

    record Collection(string Name, string Columns, string KeyColumns, string? Date = null, Clock Clock = Clock.Date,
        string? Condition = null, bool Binary = false)
    {
        public string[] Keys { get; } = KeyColumns.Split(',');
        public bool SourceFilter => Columns.Split(',').Contains("source_id");
        public bool DatasetFilter => Columns.Split(',').Contains("dataset");
        public bool MetricFilter => Columns.Split(',').Contains("metric");
    }
    record RowRequest(string Dataset, DateOnly? From = null, DateOnly? To = null, Guid? SourceId = null,
        string? SourceDataset = null, string? Metric = null, int Limit = 25, string? Cursor = null);
    record RecordRequest(string Reference, int Offset = 0);
    record PageCursor(RowRequest Selection, JsonElement Key);
    record RowReference(string Dataset, JsonElement Key);
    record Row(string Key, string? Value, int Bytes, int? FileBytes);
    record Chunk(byte[] Data, int TotalBytes);

    const string SourceDayAllowed = "NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=t.source_id AND x.day=t.day)";
    const string ActiveJournal = "NOT t.deleted AND NOT EXISTS(SELECT FROM erased_entries x WHERE x.id=t.id)";
    static readonly Collection[] Collections =
    [
        new("sources", "id,kind,label,entity,interval_minutes,start_day,backfill_day,paused,last_success,live_enabled", "id"),
        new("entry_types", "key,version,label,fields", "key,version"),
        new("entries", "id,type,type_version,observed_at,recorded_at,ingested_at,zone,values_json,version,input_method",
            "id", "observed_at", Clock.Timestamp, ActiveJournal),
        new("entry_revisions", "entry_id,version,observed_at,values_json,replaced_at", "entry_id,version", "observed_at",
            Clock.Timestamp, "EXISTS(SELECT FROM entries e WHERE e.id=t.entry_id AND NOT e.deleted) AND NOT EXISTS(SELECT FROM erased_entries x WHERE x.id=t.entry_id)"),
        new("raw_records", "source_id,dataset,day,hash,received_at,payload", "source_id,dataset,day,hash", "day", Condition: SourceDayAllowed),
        new("points", "source_id,dataset,day,metric,observed_at,value,state,unit", "source_id,dataset,day,metric,observed_at", "day", Condition: SourceDayAllowed),
        new("nights", "source_id,day,start_at,end_at,seconds,score", "source_id,day", "day", Condition: SourceDayAllowed),
        new("source_windows", "source_id,dataset,day,received_at,record_count", "source_id,dataset,day", "day", Condition: SourceDayAllowed),
        new("night_corrections", "source_id,day,revision,recorded_at,original_seconds,original_score,seconds,score",
            "source_id,day,revision", "day", Condition: SourceDayAllowed),
        new("home_attributes", "source_id,attribute_name,unit_attribute,fixed_unit", "source_id"),
        new("home_entity_periods", "source_id,until_at,entity", "source_id,until_at", "until_at", Clock.Timestamp),
        new("analysis_experiments", "id,name,baseline_start,change_start,end_day", "id", "baseline_start"),
        new("experiment_protocols", "experiment_id,version,created_at,definition,phases", "experiment_id,version", "created_at", Clock.Timestamp),
        new("experiment_days", "experiment_id,version,day,adherence,illness,travel,note,revision", "experiment_id,version,day", "day"),
        new("route_points", "device_id,id,session_id,observed_ms,received_ms,elapsed_nanos,latitude,longitude,accuracy_meters,provider,precise_permission,profile,interval_seconds,gap_before,zone,mock,accepted_by,ingested_at",
            "device_id,id", "observed_ms", Clock.Milliseconds),
        new("screen_intervals", "device_id,id,start_ms,end_ms,interactive,accepted_by,ingested_at", "device_id,id", "start_ms", Clock.Milliseconds),
        new(GoogleTimelineImport.Table, GoogleTimelineImport.Columns + ",ingested_at", "id", "start_ms", Clock.Milliseconds),
        new("google_timeline_evidence", "record_id,route_evidence", "record_id"),
        new(LocationVisitNames.Table, LocationVisitNames.ReuseColumns, "id", "start_ms", Clock.Milliseconds),
        new(LocationTripModes.Table, LocationTripModes.Columns, "id", "start_ms", Clock.Milliseconds),
        new(ManualLocationVisits.Table, ManualLocationVisits.Columns, "id", "start_ms", Clock.Milliseconds),
        new(ManualLocationTrips.Table, ManualLocationTrips.Columns, "id", "start_ms", Clock.Milliseconds),
        new("meal_photos", "id,entry_id,checksum", "id",
            Condition: "EXISTS(SELECT FROM entries e WHERE e.id=t.entry_id AND NOT e.deleted) AND NOT EXISTS(SELECT FROM erased_photos x WHERE x.id=t.id)",
            Binary: true),
    ];
    static readonly Dictionary<string, Collection> ByName = Collections.ToDictionary(c => c.Name, StringComparer.Ordinal);
    readonly IDataProtector cursorProtector = protection.CreateProtector("Life.McpRaw.Page.v1");
    readonly IDataProtector recordProtector = protection.CreateProtector("Life.McpRaw.Record.v1");

    internal static readonly Dictionary<string, Tool> Tools = LoadTools();

    static Dictionary<string, Tool> LoadTools()
    {
        using var resource = typeof(McpRawData).Assembly.GetManifestResourceStream("Life.McpRawTools")
            ?? throw new InvalidOperationException("The raw MCP tool catalog is missing.");
        using var document = JsonDocument.Parse(resource);
        return document.RootElement.EnumerateObject().ToDictionary(item => item.Name, item => new Tool
        {
            Name = item.Name,
            Description = item.Value.GetProperty("description").GetString(),
            InputSchema = item.Value.GetProperty("inputSchema").Clone(),
            Annotations = new ToolAnnotations { ReadOnlyHint = true, OpenWorldHint = false, DestructiveHint = false },
        }, StringComparer.Ordinal);
    }

    internal static bool IsTool(string? name) => name != null && Tools.ContainsKey(name);

    internal async Task<object> Execute(string name, JsonElement arguments, CancellationToken ct) => name switch
    {
        ListTool when arguments.ValueKind == JsonValueKind.Object && !arguments.EnumerateObject().Any() => new
        {
            zone = zone.Id,
            datasets = Collections.Select(table => new
            {
                name = table.Name,
                columns = table.Columns.Split(','),
                dateColumn = table.Date,
                dateKind = table.Date == null ? null : table.Clock.ToString(),
                sourceFilter = table.SourceFilter,
                datasetFilter = table.DatasetFilter,
                metricFilter = table.MetricFilter,
                fileContentType = table.Binary ? "image/bmp" : null,
            }),
        },
        RowsTool => await ReadRows(Read<RowRequest>(arguments), ct),
        RecordTool => await ReadRecord(Read<RecordRequest>(arguments), ct),
        _ => throw new ArgumentException("Unknown raw-data tool or arguments."),
    };

    async Task<object> ReadRows(RowRequest input, CancellationToken ct)
    {
        var table = Find(input.Dataset);
        var selection = input with { Cursor = null };
        if (input.Limit is < 1 or > 100 || input.From > input.To
            || input.From is { Year: < 100 or > 9998 } || input.To is { Year: < 100 or > 9998 }
            || (table.Date == null && (input.From != null || input.To != null))
            || (!table.SourceFilter && input.SourceId != null)
            || (!table.DatasetFilter && input.SourceDataset != null) || input.SourceDataset?.Length > 120
            || (!table.MetricFilter && input.Metric != null) || input.Metric?.Length > 160)
            throw new ArgumentException("Choose a supported filter and a page size from 1 to 100.");
        string? key = null;
        if (input.Cursor != null)
        {
            var cursor = Unprotect<PageCursor>(input.Cursor, cursorProtector);
            if (cursor.Selection != selection) throw new ArgumentException("Keep the filters and page size unchanged when paging.");
            key = cursor.Key.GetRawText();
        }
        var filters = new List<string> { table.Condition ?? "TRUE" };
        if (key != null) filters.Add(KeyComparison(table, ">"));
        if (input.SourceId != null) filters.Add("t.source_id=@SourceId");
        if (input.SourceDataset != null) filters.Add("t.dataset=@SourceDataset");
        if (input.Metric != null) filters.Add("t.metric=@Metric");
        var parameters = new DynamicParameters(new { key, input.SourceId, input.SourceDataset, input.Metric, limit = input.Limit + 1 });
        if (input.From is { } from)
        {
            filters.Add($"t.{table.Date}>=@start");
            parameters.Add("start", Boundary(from, table.Clock));
        }
        if (input.To is { } to)
        {
            filters.Add($"t.{table.Date}<@stop");
            parameters.Add("stop", Boundary(to.AddDays(1), table.Clock));
        }
        var json = JsonProjection(table);
        var ordering = string.Join(',', table.Keys.Select(name => $"t.{name}"));
        var keyProjection = string.Join(',', table.Keys.Select(name => $"'{name}',t.{name}"));
        // All SQL identifiers come from the collection list. Filters and cursor values are typed parameters.
        await using var connection = await db.OpenConnectionAsync(ct);
        var candidates = await connection.QueryAsync<Row>(new CommandDefinition($"""
            SELECT jsonb_build_object({keyProjection})::text AS Key,
                CASE WHEN octet_length(p.value)<={InlineBytes} THEN p.value END AS Value,
                octet_length(p.value) AS Bytes,{(table.Binary ? "octet_length(t.image)" : "NULL::int")} AS FileBytes
            FROM {table.Name} t CROSS JOIN LATERAL (SELECT {json} AS value) p
            WHERE {string.Join(" AND ", filters)}
            ORDER BY {ordering} LIMIT @limit
            """, parameters, commandTimeout: 15, cancellationToken: ct));
        var rows = new List<object>();
        var budget = PageBytes;
        JsonElement? last = null;
        var more = false;
        foreach (var row in candidates)
        {
            var cost = (row.Value == null ? 0 : row.Bytes) + 768;
            if (rows.Count == input.Limit || cost > budget)
            {
                more = true;
                break;
            }
            budget -= cost;
            last = JsonSerializer.Deserialize<JsonElement>(row.Key);
            rows.Add(new
            {
                key = last.Value,
                value = row.Value == null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(row.Value),
                reference = row.Value == null || table.Binary
                    ? Protect(new RowReference(table.Name, last.Value), recordProtector) : null,
                bytes = row.FileBytes ?? row.Bytes,
            });
        }
        return new
        {
            dataset = table.Name,
            rows,
            nextCursor = more ? Protect(new PageCursor(selection, last!.Value), cursorProtector) : null,
        };
    }

    async Task<object> ReadRecord(RecordRequest request, CancellationToken ct)
    {
        if (request.Offset is < 0 or int.MaxValue) throw new ArgumentException("Supply a valid byte offset.");
        var reference = Unprotect<RowReference>(request.Reference, recordProtector);
        var table = Find(reference.Dataset);
        var bytes = table.Binary ? "t.image" : $"convert_to({JsonProjection(table)},'UTF8')";
        await using var connection = await db.OpenConnectionAsync(ct);
        var chunk = await connection.QuerySingleOrDefaultAsync<Chunk>(new CommandDefinition($"""
            SELECT substring(b.value FROM @start FOR {ChunkBytes}) AS Data,octet_length(b.value) AS TotalBytes
            FROM {table.Name} t CROSS JOIN LATERAL (SELECT {bytes} AS value) b
            WHERE {KeyComparison(table, "=")} AND ({table.Condition ?? "TRUE"})
            """, new { start = request.Offset + 1, key = reference.Key.GetRawText() },
            commandTimeout: 15, cancellationToken: ct));
        if (chunk == null || request.Offset >= chunk.TotalBytes) throw new ArgumentException("The record or byte offset is unavailable.");
        var end = request.Offset + chunk.Data.Length;
        return new
        {
            dataset = table.Name,
            contentType = table.Binary ? "image/bmp" : "application/json",
            encoding = "base64",
            offset = request.Offset,
            totalBytes = chunk.TotalBytes,
            data = Convert.ToBase64String(chunk.Data),
            nextOffset = end < chunk.TotalBytes ? (int?)end : null,
        };
    }

    object Boundary(DateOnly day, Clock clock) => clock switch
    {
        Clock.Timestamp => Database.Midnight(day, zone),
        Clock.Milliseconds => new DateTimeOffset(Database.Midnight(day, zone)).ToUnixTimeMilliseconds(),
        _ => day,
    };

    static string JsonProjection(Collection table) =>
        $"to_jsonb((SELECT selected FROM (SELECT {string.Join(',', table.Columns.Split(',').Select(name => $"t.{name}"))}) selected))::text";

    static string KeyComparison(Collection table, string comparison) =>
        $"ROW({string.Join(',', table.Keys.Select(name => $"t.{name}"))}) {comparison} "
        + $"(SELECT {string.Join(',', table.Keys)} FROM jsonb_populate_record(NULL::{table.Name},CAST(@key AS jsonb)))";

    static Collection Find(string? name) => name != null && ByName.TryGetValue(name, out var table) ? table
        : throw new ArgumentException("Choose a dataset from list_raw_datasets.");

    static T Read<T>(JsonElement input)
    {
        try { return ReportSharePolicy.Read<T>(input) ?? throw new JsonException(); }
        catch (JsonException) { throw new ArgumentException("Provide valid raw-data tool arguments."); }
    }

    static string Protect<T>(T value, IDataProtector protector) =>
        protector.Protect(JsonSerializer.Serialize(value, Database.Json));

    static T Unprotect<T>(string? value, IDataProtector protector)
    {
        if (value is not { Length: > 0 and <= 4096 }) throw new ArgumentException("Provide a valid cursor or record reference.");
        try { return JsonSerializer.Deserialize<T>(protector.Unprotect(value), Database.Json) ?? throw new JsonException(); }
        catch (Exception problem) when (problem is JsonException or System.Security.Cryptography.CryptographicException)
        { throw new ArgumentException("Provide a valid cursor or record reference."); }
    }
}
