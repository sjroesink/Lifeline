using System.Text.Json;
using Npgsql;

namespace Life;

internal sealed record AndroidMapRegionInfo(string Name, long SizeBytes, string Sha256);

internal static class AndroidMapRegion
{
    const string Route = "/offline-map";
    const long MaximumBytes = 2L * 1024 * 1024 * 1024;
    sealed record Manifest(string? Name, string? Sha256);

    internal static void Map(RouteGroupBuilder mobile)
    {
        mobile.MapGet(Route, Describe).ExcludeFromDescription();
        mobile.MapGet(Route + ".map", Download).ExcludeFromDescription();
    }

    static async Task<IResult> Describe(HttpContext context, IConfiguration config, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!await IsPaired(context, db, ct)) return Results.Unauthorized();
        var (info, _) = Find(config);
        return info != null ? Results.Ok(info) : Results.NotFound();
    }

    static async Task<IResult> Download(HttpContext context, IConfiguration config, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!await IsPaired(context, db, ct)) return Results.Unauthorized();
        var (info, path) = Find(config);
        if (info == null) return Results.NotFound();
        if (context.Request.Headers.IfMatch.ToString() != $"\"{info.Sha256}\"")
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        FileStream stream;
        try { stream = File.OpenRead(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Results.NotFound(); }
        if (stream.Length != info.SizeBytes)
        {
            await stream.DisposeAsync();
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        }
        return Results.File(stream, "application/octet-stream");
    }

    static (AndroidMapRegionInfo? Info, string Path) Find(IConfiguration config)
    {
        var directory = config["ANDROID_MAP_DIR"] is { Length: > 0 } configured ? configured : "/maps";
        var file = new FileInfo(Path.Combine(directory, "android-region.map"));
        var descriptor = new FileInfo(Path.Combine(directory, "android-region.json"));
        try
        {
            if (!file.Exists || file.Length is < 24 or > MaximumBytes || !descriptor.Exists || descriptor.Length is < 2 or > 4096)
                return (null, file.FullName);
            using var stream = descriptor.OpenRead();
            var manifest = JsonSerializer.Deserialize<Manifest>(stream, Database.Json);
            var name = manifest?.Name?.Trim();
            var sha = manifest?.Sha256;
            if (name is null or { Length: 0 or > 120 } || name.Any(char.IsControl) || sha is not { Length: 64 } || !sha.All(Uri.IsHexDigit))
                return (null, file.FullName);
            return (new(name, file.Length, sha.ToLowerInvariant()), file.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, file.FullName);
        }
    }

    static async Task<bool> IsPaired(HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        if (await MobileDevices.PairedId(context, connection, tx) == null) return false;
        await tx.CommitAsync(ct);
        return true;
    }
}
