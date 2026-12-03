using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Life;

static class MealNutritionChecks
{
    public static async Task Run(HttpClient http)
    {
        async Task<Guid> Add(string type, string at, object values, string zone = "Europe/Amsterdam")
        {
            var id = Guid.NewGuid();
            using var response = await http.PostAsJsonAsync("entries", new { id, type, typeVersion = 1,
                observedAt = at, recordedAt = "2016-04-04T12:00:00Z", zone, values });
            response.EnsureSuccessStatusCode();
            return id;
        }
        Task<Guid> Confirm(string day, string zone = "Europe/Amsterdam") =>
            Add("journal.food_complete", day + "T12:00:00Z", new { day }, zone);
        Task<Guid> Meal(string at, params object[] ingredients) =>
            Add("meal", at, new { name = "Fixture", moment = JournalLabels.Get("Lunch"), ingredients });
        const string path = "analyses/meal-nutrition?end=2016-03-28&days=6&nutrient=";
        foreach (var day in new[] { "2016-03-23", "2016-03-25", "2016-03-26", "2016-03-27", "2016-03-27" })
            await Confirm(day);
        await Confirm("2016-03-28", "UTC");
        await Meal("2016-03-25T10:00:00Z", new { name = "First", grams = 50, protein = 10, fat = 2 },
            new { name = "Second", grams = 100, fat = 1 });
        var emptyMeal = await Meal("2016-03-26T14:00:00Z");
        await Meal("2016-03-26T22:59:59Z", new { name = "Evening", grams = 100, protein = 7 });
        await Meal("2016-03-26T23:00:00Z", new { name = "Start of summer time day", grams = 100, protein = 10 });
        await Meal("2016-03-27T21:59:59Z", new { name = "Late snack", grams = 50, protein = 4, portionOrigin = "estimated" });
        await Meal("2016-03-27T22:00:00Z", new { name = "Following day", grams = 25, protein = 0 });
        await Add("journal.recipe", "2016-03-27T12:00:00Z", new { name = "Batch", servings = 8,
            ingredients = new[] { new { name = "Fixture", grams = 800, protein = 50 } } });

        var report = await http.GetFromJsonAsync<JsonElement>(path + "protein");
        var rows = report.GetProperty("days").EnumerateArray().ToArray();
        bool Missing(JsonElement row, string key) => row.GetProperty(key).ValueKind == JsonValueKind.Null;
        if (rows.Length != 6 || report.GetProperty("completeDays").GetInt32() != 2
            || report.GetProperty("dailyMean").GetDouble() != 6
            || rows[0].GetProperty("total").GetDouble() != 0 || !Missing(rows[1], "total")
            || !Missing(rows[1], "knownAmount") || !Missing(rows[2], "total")
            || rows[2].GetProperty("knownAmount").GetDouble() != 5 || rows[2].GetProperty("knownIngredients").GetInt32() != 1
            || !Missing(rows[3], "total") || rows[3].GetProperty("unlistedMeals").GetInt32() != 1
            || rows[4].GetProperty("meals").GetInt32() != 2 || rows[4].GetProperty("total").GetDouble() != 12
            || rows[4].GetProperty("estimatedIngredients").GetInt32() != 1
            || rows[5].GetProperty("confirmed").GetBoolean() || !Missing(rows[5], "total")
            || rows[5].GetProperty("knownAmount").GetDouble() != 0)
            throw new Exception("Daily nutrition totals must preserve missingness, explicit zero, scope and local midnight.");
        var fat = await http.GetFromJsonAsync<JsonElement>(path + "fat");
        if (fat.GetProperty("days")[2].GetProperty("total").GetDouble() != 2
            || !Missing(fat.GetProperty("days")[4], "total"))
            throw new Exception("Each nutrient needs its own coverage.");
        using var deletion = new HttpRequestMessage(HttpMethod.Delete, "entries/" + emptyMeal);
        deletion.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        (await http.SendAsync(deletion)).EnsureSuccessStatusCode();
        var after = await http.GetFromJsonAsync<JsonElement>(path + "protein");
        if (after.GetProperty("days")[3].GetProperty("total").GetDouble() != 7 ||
            (await http.GetAsync(path + "invalid")).StatusCode != HttpStatusCode.BadRequest ||
            (await http.GetAsync(path.Replace("days=6", "days=367") + "fat")).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Meal report erasure or parameter bounds failed.");
        Console.WriteLine("OK meal nutrient subtotals, estimated inputs, coverage, DST boundaries, preparation exclusion and erasure");
    }
}
