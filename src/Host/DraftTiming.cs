using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Life;

sealed record DraftDayHint(DateOnly Day, string Quote);
sealed record DraftClockHint(string Quote, string[] Clocks);
sealed record DraftTiming(DateTimeOffset? ObservedAt, DraftDayHint? DayHint, DraftClockHint? ClockHint = null)
{
    static Regex LocalPattern(string key) => new(JournalLabels.Get(key),
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Regex Boundary = LocalPattern("Draft event boundary pattern");
    static readonly Regex RelativeDay = LocalPattern("Draft relative day pattern");
    static readonly Regex DayClock = LocalPattern("Relative day clock prefix");
    static readonly Regex Qualifier = LocalPattern("Draft event qualifier pattern");
    static readonly Regex SpokenClock = LocalPattern("Spoken journal clock pattern");
    static readonly string[] HourWords = JournalLabels.Get("Spoken journal hour names").Split('|');
    static readonly Regex NumericClock = new(@"\b(?:[01]?\d|2[0-3])[:.][0-5]\d\b");

    internal static DraftTiming Read(DraftRequest input, JsonElement draft, TimeZoneInfo zone)
    {
        var fragment = draft.String("fragment")?.Trim();
        if (string.IsNullOrEmpty(fragment) || !input.Text.Contains(fragment, StringComparison.Ordinal))
            return new(null, null);
        // A provider can include a leading conjunction, a quantity correction or an uncertainty note.
        // A second event or a correction that supplies a new time needs the owner's review.
        var parts = Boundary.Split(fragment).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
        if (parts.Length == 0 || parts.Skip(1).Any(s => !Qualifier.IsMatch(s) ||
            DraftAssistant.HasQuotedTime(s, s) || RelativeDay.IsMatch(s))) return new(null, null);
        var excerpt = parts[0];
        var clauses = Boundary.Split(input.Text).Select(s => s.Trim())
            .Where(s => s.Contains(excerpt, StringComparison.Ordinal)).Take(2).ToArray();
        if (clauses.Length != 1) return new(null, null);
        var clause = clauses[0];
        if (clause.IndexOf(excerpt, StringComparison.Ordinal) != clause.LastIndexOf(excerpt, StringComparison.Ordinal))
            return new(null, null);

        var reference = DateTimeOffset.Parse(input.Reference, CultureInfo.InvariantCulture);
        var referenceDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(reference, zone).Date);
        var days = RelativeDay.Matches(clause);
        if (days.Count > 1) return new(null, null);
        DraftDayHint? hint = null;
        if (days.Count == 1)
        {
            var phrase = days[0];
            var daysAgo = phrase.Groups["twoDaysAgo"].Success ? 2 : phrase.Groups["yesterday"].Success ? 1 : 0;
            if (referenceDay.DayNumber < daysAgo) return new(null, null);
            hint = new(referenceDay.AddDays(-daysAgo), phrase.Value);
        }
        var spoken = SpokenClock.Matches(clause);
        var numericCount = NumericClock.Matches(clause).Count;
        if (spoken.Count + numericCount > 1) return new(null, hint);
        var prefix = DayClock.Match(clause);
        if (hint != null && prefix.Success && numericCount == 1)
        {
            var clock = prefix.Groups["clock"].Value.Replace('.', ':').PadLeft(5, '0');
            var wall = hint.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T" + clock;
            var instant = DraftAssistant.ResolveLocalTime(wall, zone);
            var repeated = instant == null && zone.IsAmbiguousTime(DateTime.ParseExact(wall, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture));
            return new(instant, hint, repeated ? new(prefix.Value, [clock]) : null);
        }
        if (spoken.Count == 1)
        {
            var phrase = spoken[0];
            var token = phrase.Groups["hour"].Value.ToLowerInvariant().Replace('é', 'e');
            if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var hour))
                hour = Array.FindIndex(HourWords, word => word.Equals(token, StringComparison.OrdinalIgnoreCase));
            if (hour < 0 || hour > 23) return new(null, hint);
            var minute = phrase.Groups["half"].Success ? -30 : phrase.Groups["before"].Success ? -15 :
                phrase.Groups["after"].Success ? 15 : 0;
            var first = new TimeOnly(hour, 0).AddMinutes(minute);
            if (hour is >= 1 and <= 12 && first.Hour >= 12) first = first.AddHours(-12);
            string Clock(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
            string[] clocks = hour is >= 1 and <= 12 ? [Clock(first), Clock(first.AddHours(12))] : [Clock(first)];
            return new(null, hint, new(phrase.Value, clocks));
        }
        var quote = draft.String("timeQuote");
        if (!DraftAssistant.HasQuotedTime(quote, clause))
            return new(null, hint);
        var local = DraftAssistant.ResolveLocalTime(draft.String("observedAt"), zone);
        if (local == null || (hint != null && DateOnly.FromDateTime(local.Value.DateTime) != hint.Day))
            return new(null, hint);
        var numeric = NumericClock.Match(quote!);
        if (numeric.Success && local.Value.ToString("HH:mm", CultureInfo.InvariantCulture) != numeric.Value.Replace('.', ':').PadLeft(5, '0'))
            return new(null, hint);
        return new(local, hint);
    }
}
