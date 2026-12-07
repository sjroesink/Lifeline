using System.Data;
using System.Globalization;
using System.Text;
using Npgsql;

namespace Life;

static class SeriesExport
{
    const string Header = "source_id,source_label,dataset,metric,unit,reporting_day,observed_at_utc,observed_at_local,reporting_zone,value,state,value_status";

    internal static IResult Download(Guid source, string dataset, string metric, DateOnly from, DateOnly to,
        HttpRequest request, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        if (from > to)
            throw new ArgumentException("Supply an ordered measurement date range.");
        if (!request.Query.TryGetValue("unit", out var unit) || unit.Count != 1)
            throw new ArgumentException("Select the measurement unit for this series.");

        var selectedUnit = unit.ToString();
        var seriesColumns = string.Join(',', TextCell(dataset), TextCell(metric), TextCell(selectedUnit));
        var sourceId = source.ToString("D");
        var zoneColumn = TextCell(zone.Id);
        var filename = FormattableString.Invariant($"lifeline-measurements-{from:yyyy-MM-dd}-{to:yyyy-MM-dd}.csv");
        return Results.Stream(async stream =>
        {
            await using var connection = await db.OpenConnectionAsync(ct);
            await using var command = new NpgsqlCommand("""
                SELECT s.label,p.day,p.observed_at,p.value,p.state
                FROM points p JOIN sources s ON s.id=p.source_id
                WHERE p.source_id=@source AND p.dataset=@dataset AND p.metric=@metric AND p.unit=@unit
                    AND p.day BETWEEN @from AND @to
                    AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND x.day=p.day)
                ORDER BY p.day,p.observed_at
                """, connection);
            command.Parameters.AddWithValue("source", source);
            command.Parameters.AddWithValue("dataset", dataset);
            command.Parameters.AddWithValue("metric", metric);
            command.Parameters.AddWithValue("unit", selectedUnit);
            command.Parameters.AddWithValue("from", from);
            command.Parameters.AddWithValue("to", to);

            await using var rows = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 65536, leaveOpen: true) { NewLine = "\r\n" };
            await writer.WriteLineAsync(Header.AsMemory(), ct);
            while (await rows.ReadAsync(ct))
            {
                var label = rows.GetString(0);
                var day = rows.GetFieldValue<DateOnly>(1);
                var observed = rows.GetFieldValue<DateTimeOffset>(2);
                var local = TimeZoneInfo.ConvertTime(observed, zone);
                var value = rows.IsDBNull(3) ? (double?)null : rows.GetDouble(3);
                var state = rows.IsDBNull(4) ? null : rows.GetString(4);
                var numeric = value is double number && double.IsFinite(number);
                var status = numeric ? "numeric" : value != null ? "non_finite" : state != null ? "state" : "missing";
                var line = string.Join(',', sourceId, TextCell(label), seriesColumns,
                    Format(day), Format(observed), Format(local), zoneColumn,
                    numeric ? value.GetValueOrDefault().ToString("R", CultureInfo.InvariantCulture) : "", TextCell(state), status);
                await writer.WriteLineAsync(line.AsMemory(), ct);
            }
        }, "text/csv; charset=utf-8", filename);
    }

    static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    static string Format(DateTimeOffset time) => time.ToString("O", CultureInfo.InvariantCulture);

    static string TextCell(string? value)
    {
        if (value == null) return "";
        var trimmed = value.TrimStart();
        // A leading apostrophe protects formula-like text and is itself escaped for round-trip decoding.
        var prefix = value.Length > 0 && (char.IsControl(value[0]) || value[0] == '\''
            || (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠' or '\uFEFF'))
            ? "'" : "";
        return "\"" + prefix + value.Replace("\"", "\"\"") + "\"";
    }
}
