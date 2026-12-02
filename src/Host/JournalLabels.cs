using System.Text.Json;

namespace Life;

internal static class JournalLabels
{
    // Version 1 entries store localized choice values. Keep their spelling stable when reading old journals.
    private static readonly Dictionary<string, string> Labels = Load();

    internal static string Get(string key) => Labels[key];

    private static Dictionary<string, string> Load()
    {
        using var resource = typeof(JournalLabels).Assembly.GetManifestResourceStream(
            "Life.JournalLabels"
        ) ?? throw new InvalidOperationException("The built-in journal labels are missing.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(resource)
            ?? throw new InvalidDataException("Invalid journal labels.");
    }
}
