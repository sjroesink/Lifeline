using System.IO.Compression;

namespace Life;

internal static class GoogleTimelineArchive
{
    const int MaxFiles = 4_000;
    const long MaxExpandedBytes = 8L * 1024 * 1024 * 1024;
    const long MaxJsonBytes = 2L * 1024 * 1024 * 1024;

    internal static async Task<int> Read(Stream source, Func<Stream, long?, Task<bool>> readJson, CancellationToken ct)
    {
        // ZipArchive needs random access to the directory at the end. Spool with owner-only permissions.
        var options = new FileStreamOptions
        {
            Access = FileAccess.ReadWrite, Mode = FileMode.CreateNew, Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose,
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var file = new FileStream(Path.Combine(Path.GetTempPath(), $"life-timeline-{Guid.NewGuid():N}"), options);
        await source.CopyToAsync(file, ct);
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.Entries.Count > MaxFiles) throw new InvalidDataException("Too many files in a Timeline archive.");
        long expanded = 0;
        var ignored = 0;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var path = entry.FullName.Replace('\\', '/');
            if (path.EndsWith('/')) continue;
            if (!IsLocationFile(path))
            {
                ignored++;
                continue;
            }
            if (entry.Length > MaxJsonBytes || entry.Length > MaxExpandedBytes - expanded)
                throw new InvalidDataException("A Timeline archive exceeds the expanded size limit.");
            expanded += entry.Length;
            await using var stream = entry.Open();
            if (!await readJson(stream, entry.Length)) ignored++;
        }
        return ignored;
    }

    static bool IsLocationFile(string path)
    {
        var parts = path.Split('/');
        if (parts.Any(p => p is "" or "." or "..")) return false;
        var file = parts[^1];
        if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return false;
        var folders = parts.AsSpan(0, parts.Length - 1);
        foreach (var folder in folders)
            if (folder.Equals("Semantic Location History", StringComparison.OrdinalIgnoreCase)) return true;

        var isLocationFolder = false;
        foreach (var folder in folders)
            isLocationFolder |= folder.Equals("Location History", StringComparison.OrdinalIgnoreCase) ||
                folder.Equals("Location History (Timeline)", StringComparison.OrdinalIgnoreCase) ||
                folder.Equals("Locatiegeschiedenis", StringComparison.OrdinalIgnoreCase);
        if (parts.Length > 1 && !isLocationFolder) return false;
        return file.Equals("Records.json", StringComparison.OrdinalIgnoreCase) ||
            file.Equals("Location History.json", StringComparison.OrdinalIgnoreCase) ||
            file.Equals("Locations.json", StringComparison.OrdinalIgnoreCase) ||
            file.Equals("Timeline.json", StringComparison.OrdinalIgnoreCase) ||
            file.Equals("location-history.json", StringComparison.OrdinalIgnoreCase) ||
            (file.Length > 10 && file[4] == '_' && int.TryParse(file.AsSpan(0, 4), out var year) && year is >= 1970 and <= 9998);
    }
}
