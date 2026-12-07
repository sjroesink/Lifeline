using System.Data;
using System.Globalization;
using Dapper;
using Npgsql;

namespace Life;

record FoodSymptomRequest(DateOnly End, int Days, int Hours, string Symptom);
record IngredientFrequency(string Name, int Onset, int Control, int Both, int Neither, double? DifferencePoints)
{
    public int OnsetOnly => Onset - Both;
    public int ControlOnly => Control - Both;
}
record FoodSymptomReport(string Method, DateOnly From, DateOnly End, string Zone, int Hours,
    int OnsetDays, int Conflicting, int MissingControl, int Clock, int MissingDiary, int UnknownMeals,
    int Eligible, IngredientFrequency[] Ingredients);

static class FoodSymptom
{
    internal const string HeadacheMethod = "food-headache-week-matched-v1";
    internal const string NamedMethod = "food-named-symptom-week-matched-v1";
    internal const int ControlDaysEarlier = 7;
    internal const int MinimumPairs = 5;
    record Confirmation(string Type, string Day);

    sealed class Meal
    {
        public DateTime At { get; init; }
        public string[] Ingredients { get; init; } = [];
    }

    record Window(HashSet<string> Ingredients, bool MissingDiary, bool UnknownMeal);

    internal static async Task<string[]> Names(DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone)
    {
        var from = JournalAnalyses.RangeStart(end, days);
        await using var connection = await db.OpenConnectionAsync();
        return (await connection.QueryAsync<string>("""
            SELECT min(btrim(values_json->>'name')) FROM entries
            WHERE type='symptom' AND NOT deleted AND observed_at>=@start AND observed_at<@until
                AND btrim(values_json->>'name')<>''
            GROUP BY lower(btrim(values_json->>'name')) ORDER BY count(*) DESC,min(btrim(values_json->>'name')) LIMIT 100
            """, new { start = Database.Midnight(from, zone), until = Database.Midnight(end.AddDays(1), zone) })).ToArray();
    }

    internal static Task<FoodSymptomReport> NamedReport(FoodSymptomRequest request, NpgsqlDataSource db, TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(request.Symptom) || request.Symptom.Length > 8000)
            throw new ArgumentException("Enter a symptom from the journal.");
        return Report(db, zone, JournalAnalyses.RangeStart(request.End, request.Days), request.End, request.Hours, request.Symptom.Trim());
    }

    internal static async Task<FoodSymptomReport> Report(
        NpgsqlDataSource db,
        TimeZoneInfo zone,
        DateOnly from,
        DateOnly end,
        int hours,
        string? symptom = null
    )
    {
        if (hours is not (6 or 24))
            throw new ArgumentException("Choose a six-hour or 24-hour lookback.");
        var firstControlDay = from.AddDays(-ControlDaysEarlier);
        var start = Database.Midnight(firstControlDay, zone);
        var earliest = start.AddHours(-hours);
        var until = Database.Midnight(end.AddDays(1), zone);
        var freeType = symptom == null ? "journal.headache_free" : "journal.symptom_free";
        DateOnly Day(DateTime utc) =>
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));
        await using var connection = await db.OpenConnectionAsync();
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        using var rows = await connection.QueryMultipleAsync(
            SymptomEpisode.Query(namedSymptom: symptom != null) + """
            SELECT DISTINCT type,values_json->>'day' AS day FROM entries
            WHERE NOT deleted AND zone=@zone
                AND (type='journal.food_complete' OR (type=@freeType AND
                    (@symptom::text IS NULL OR lower(btrim(values_json->>'name'))=lower(@symptom))))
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
                freeType,
                symptom,
            },
            tx
        );
        var episodes = (await rows.ReadAsync<SymptomEpisode>()).ToArray();
        var confirmations = (await rows.ReadAsync<Confirmation>()).ToLookup(
            c => c.Type,
            c => DateOnly.ParseExact(c.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture)
        );
        var meals = (await rows.ReadAsync<Meal>()).ToLookup(m => Day(m.At));
        await tx.CommitAsync();

        var complete = confirmations["journal.food_complete"].ToHashSet();
        var free = confirmations[freeType].ToHashSet();
        var symptomatic = SymptomEpisode.SymptomaticDays(episodes, firstControlDay, end, zone);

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

        var cases = episodes.Where(h => Day(h.At) >= from).GroupBy(h => Day(h.At)).ToArray();
        int conflicting = 0,
            missingControl = 0,
            clock = 0,
            missingDiary = 0,
            unknownMeals = 0,
            eligible = 0;
        var counts = new Dictionary<string, (int Onset, int Control, int Both)>(
            StringComparer.OrdinalIgnoreCase
        );
        foreach (var onset in cases)
        {
            var at = onset.First().At;
            var localControl = TimeZoneInfo.ConvertTimeFromUtc(at, zone).AddDays(-ControlDaysEarlier);
            var controlDay = onset.Key.AddDays(-ControlDaysEarlier);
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
                    var onsetPresent = onsetWindow.Ingredients.Contains(ingredient);
                    var controlPresent = controlWindow.Ingredients.Contains(ingredient);
                    counts[ingredient] = (
                        count.Onset + (onsetPresent ? 1 : 0),
                        count.Control + (controlPresent ? 1 : 0),
                        count.Both + (onsetPresent && controlPresent ? 1 : 0)
                    );
                }
            }
        }
        var ingredients = counts.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => new IngredientFrequency(p.Key, p.Value.Onset, p.Value.Control, p.Value.Both,
                eligible - (p.Value.Onset + p.Value.Control - p.Value.Both),
                eligible >= MinimumPairs ? 100.0 * (p.Value.Onset - p.Value.Control) / eligible : null)).ToArray();
        return new(symptom == null ? HeadacheMethod : NamedMethod,
            from, end, zone.Id, hours, cases.Length, conflicting, missingControl, clock, missingDiary,
            unknownMeals, eligible, ingredients);
    }
}
