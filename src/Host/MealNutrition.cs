using System.Globalization;
using Dapper;
using Npgsql;

namespace Life;

sealed record MealNutritionDay(string Day, bool Confirmed, int Meals, int UnlistedMeals, int Ingredients,
    int KnownIngredients, int EstimatedIngredients, double? KnownAmount)
{
    public double? Total => Confirmed && UnlistedMeals == 0 && KnownIngredients == Ingredients
        ? KnownAmount ?? 0 : null;
}

sealed record MealNutritionReport(string Method, string Nutrient, string Unit, string Zone, DateOnly From,
    DateOnly To, int CompleteDays, double? DailyMean, IReadOnlyList<MealNutritionDay> Days);

static class MealNutrition
{
    internal static async Task<MealNutritionReport> Read(DateOnly end, int days, string nutrient,
        NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        var from = JournalAnalyses.RangeStart(end, days);
        if (end == DateOnly.MaxValue || nutrient is not ("kcal" or "protein" or "carbs" or "fat"))
            throw new ArgumentException("Choose a supported meal nutrient and a valid end date.");
        await using var connection = await db.OpenConnectionAsync(ct);
        var rows = (await connection.QueryAsync<MealNutritionDay>(new CommandDefinition("""
            WITH calendar AS (
                SELECT CAST(@fromDate AS date) + n AS day FROM generate_series(0, @days-1) n
            ), confirmed AS (
                SELECT DISTINCT (values_json->>'day')::date AS day FROM entries
                WHERE NOT deleted AND type='journal.food_complete' AND zone=@zone
                    AND values_json->>'day' BETWEEN @fromText AND @toText
            ), portions AS (
                SELECT (e.observed_at AT TIME ZONE @zone)::date AS day, e.id, i.item,
                    (i.item->>'grams')::numeric * (i.item ->> @nutrient)::numeric / 100 AS amount
                FROM entries e LEFT JOIN LATERAL jsonb_array_elements(
                    CASE WHEN jsonb_typeof(e.values_json->'ingredients')='array'
                         THEN e.values_json->'ingredients' ELSE '[]'::jsonb END
                ) i(item) ON true
                WHERE NOT e.deleted AND e.type='meal' AND e.observed_at>=@start AND e.observed_at<@until
            )
            SELECT to_char(c.day, 'YYYY-MM-DD') AS Day, f.day IS NOT NULL AS Confirmed,
                count(DISTINCT p.id)::int AS Meals,
                (count(p.id) FILTER (WHERE p.item IS NULL))::int AS UnlistedMeals,
                count(p.item)::int AS Ingredients, count(p.amount)::int AS KnownIngredients,
                (count(p.amount) FILTER (WHERE p.item->>'portionOrigin'='estimated'
                    OR p.item->>'nutritionOrigin'='estimated'))::int AS EstimatedIngredients,
                sum(p.amount)::double precision AS KnownAmount
            FROM calendar c LEFT JOIN confirmed f USING(day) LEFT JOIN portions p USING(day)
            GROUP BY c.day,f.day ORDER BY c.day
            """, new { fromDate = from, days, nutrient, zone = zone.Id,
                fromText = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                toText = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                start = Database.Midnight(from, zone), until = Database.Midnight(end.AddDays(1), zone) },
            cancellationToken: ct))).AsList();
        return new("meal-nutrition-v1", nutrient, nutrient == "kcal" ? "kcal" : "g", zone.Id, from, end,
            rows.Count(day => day.Total.HasValue), rows.Average(day => day.Total), rows);
    }
}
