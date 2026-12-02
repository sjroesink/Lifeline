using System.Data;
using System.Globalization;
using Dapper;
using Npgsql;

namespace Life;

static class FoodHeadache
{
    record Headache(DateTime At, string? Until, string Zone);

    record Confirmation(string Type, string Day);

    sealed class Meal
    {
        public DateTime At { get; init; }
        public string[] Ingredients { get; init; } = [];
    }

    record Window(HashSet<string> Ingredients, bool MissingDiary, bool UnknownMeal);

    internal static async Task<IResult> Report(
        NpgsqlDataSource db,
        TimeZoneInfo zone,
        DateOnly from,
        DateOnly end,
        int hours
    )
    {
        if (hours is not (6 or 24))
            throw new ArgumentException("Choose a six-hour or 24-hour lookback.");
        var firstControlDay = from.AddDays(-7);
        var start = Database.Midnight(firstControlDay, zone);
        var earliest = start.AddHours(-hours);
        var until = Database.Midnight(end.AddDays(1), zone);
        DateOnly Day(DateTime utc) =>
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));
        await using var connection = await db.OpenConnectionAsync();
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        using var rows = await connection.QueryMultipleAsync(
            """
            SELECT observed_at AS at, values_json->>'end' AS until, zone FROM entries
            WHERE NOT deleted AND type='headache' AND observed_at<@until
                AND (observed_at>=@start OR values_json->>'end' IS NOT NULL)
            ORDER BY observed_at;
            SELECT DISTINCT type,values_json->>'day' AS day FROM entries
            WHERE NOT deleted AND type IN ('journal.food_complete','journal.headache_free') AND zone=@zone
                AND values_json->>'day' BETWEEN @firstDay AND @lastDay;
            SELECT observed_at AS at,ARRAY(SELECT trim(i->>'name')
                FROM jsonb_array_elements(CASE WHEN jsonb_typeof(values_json->'ingredients')='array'
                    THEN values_json->'ingredients' ELSE '[]'::jsonb END) i
                WHERE length(trim(i->>'name'))>0) AS ingredients
            FROM entries WHERE NOT deleted AND type='meal' AND observed_at>=@earliest AND observed_at<@until;
            """,
            new
            {
                start,
                until,
                earliest,
                firstDay = Day(earliest).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                lastDay = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                zone = zone.Id,
            },
            tx
        );
        var headaches = (await rows.ReadAsync<Headache>()).ToArray();
        var confirmations = (await rows.ReadAsync<Confirmation>()).ToLookup(
            c => c.Type,
            c => DateOnly.ParseExact(c.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture)
        );
        var meals = (await rows.ReadAsync<Meal>()).ToLookup(m => Day(m.At));
        await tx.CommitAsync();

        var complete = confirmations["journal.food_complete"].ToHashSet();
        var free = confirmations["journal.headache_free"].ToHashSet();
        var symptomatic = new HashSet<DateOnly>();
        foreach (var headache in headaches)
        {
            var first = Day(headache.At);
            var last = first;
            if (EndUtc(headache) is DateTime finish && finish > headache.At)
                last = Day(finish.AddTicks(-1));
            for (
                var d = first < firstControlDay ? firstControlDay : first;
                d <= end && d <= last;
                d = d.AddDays(1)
            )
                symptomatic.Add(d);
        }

        Window Before(DateTime at)
        {
            var lo = at.AddHours(-hours);
            var ingredients = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool missing = false,
                unknown = false;
            for (var d = Day(lo); d <= Day(at.AddTicks(-1)); d = d.AddDays(1))
            {
                missing |= !complete.Contains(d);
                foreach (var m in meals[d].Where(m => m.At >= lo && m.At < at))
                {
                    unknown |= m.Ingredients.Length == 0;
                    ingredients.UnionWith(m.Ingredients);
                }
            }
            return new(ingredients, missing, unknown);
        }

        var cases = headaches.Where(h => Day(h.At) >= from).GroupBy(h => Day(h.At)).ToArray();
        int conflicting = 0,
            missingControl = 0,
            clock = 0,
            missingDiary = 0,
            unknownMeals = 0,
            eligible = 0;
        var counts = new Dictionary<string, (int Onset, int Control)>(
            StringComparer.OrdinalIgnoreCase
        );
        foreach (var onset in cases)
        {
            var at = onset.First().At;
            var localControl = TimeZoneInfo.ConvertTimeFromUtc(at, zone).AddDays(-7);
            var controlDay = onset.Key.AddDays(-7);
            if (free.Contains(onset.Key) || symptomatic.Contains(controlDay))
                conflicting++;
            else if (!free.Contains(controlDay))
                missingControl++;
            else if (zone.IsInvalidTime(localControl) || zone.IsAmbiguousTime(localControl))
                clock++;
            else
            {
                var onsetWindow = Before(at);
                var controlWindow = Before(TimeZoneInfo.ConvertTimeToUtc(localControl, zone));
                bool incomplete = onsetWindow.MissingDiary || controlWindow.MissingDiary;
                bool unknown = onsetWindow.UnknownMeal || controlWindow.UnknownMeal;
                if (incomplete)
                    missingDiary++;
                if (unknown)
                    unknownMeals++;
                if (incomplete || unknown)
                    continue;
                eligible++;
                foreach (
                    var ingredient in onsetWindow.Ingredients.Union(
                        controlWindow.Ingredients,
                        StringComparer.OrdinalIgnoreCase
                    )
                )
                {
                    var count = counts.GetValueOrDefault(ingredient);
                    counts[ingredient] = (
                        count.Onset + (onsetWindow.Ingredients.Contains(ingredient) ? 1 : 0),
                        count.Control + (controlWindow.Ingredients.Contains(ingredient) ? 1 : 0)
                    );
                }
            }
        }
        return Results.Ok(
            new
            {
                method = "food-headache-week-matched-v1",
                from,
                end,
                zone = zone.Id,
                hours,
                onsetDays = cases.Length,
                conflicting,
                missingControl,
                clock,
                missingDiary,
                unknownMeals,
                eligible,
                ingredients = counts
                    .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(p => new
                    {
                        name = p.Key,
                        onset = p.Value.Onset,
                        control = p.Value.Control,
                        differencePoints = eligible >= 5
                            ? (double?)(100.0 * (p.Value.Onset - p.Value.Control) / eligible)
                            : null,
                    }),
            }
        );
    }

    static DateTime? EndUtc(Headache h)
    {
        if (
            !DateTime.TryParse(
                h.Until,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var end
            )
        )
            return null;
        if (end.Kind != DateTimeKind.Unspecified)
            return end.ToUniversalTime();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(h.Zone);
        // A missing or repeated clock time still establishes symptoms on that local date.
        if (zone.IsInvalidTime(end))
            end = end.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(end, zone);
    }
}
