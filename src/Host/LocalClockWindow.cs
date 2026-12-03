using System.Globalization;

namespace Life;

static class LocalClockWindow
{
    internal static void Validate(string? fromClock, string? untilClock, bool? strictStart)
    {
        static bool Valid(string? value) => value == null ||
            TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        if (!Valid(fromClock) || !Valid(untilClock) || (fromClock != null && fromClock == untilClock)
            || (strictStart == true && fromClock == null))
            throw new ArgumentException("Select distinct local clock limits in HH:mm format.");
    }

    // Both summaries expose the observation's local time as local.clock.
    internal const string Bounds = """
        CROSS JOIN LATERAL (SELECT
            @fromClock::time IS NULL OR CASE WHEN @strict THEN local.clock > @fromClock::time
                ELSE local.clock >= @fromClock::time END AS above_start,
            @untilClock::time IS NULL OR local.clock < @untilClock::time AS below_end) bounds
        """;
    internal const string Includes = """
        CASE WHEN @fromClock::time > @untilClock::time THEN above_start OR below_end
            ELSE above_start AND below_end END
        """;
}
