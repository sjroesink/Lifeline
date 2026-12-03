using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Life;

sealed class RecipeChecks
{
    readonly Guid preparation = Guid.NewGuid();
    readonly Guid meal = Guid.NewGuid();
    readonly DateTimeOffset when = new(2009, 5, 1, 12, 0, 0, TimeSpan.Zero);
    JsonElement originalMeal;

    object Entry(Guid id, string type, int version, object values) => new
    {
        id, type, typeVersion = version, observedAt = when, recordedAt = when, zone = "Europe/Amsterdam", values,
    };

    public async Task Seed(HttpClient http)
    {
        var ingredients = new[] { new { name = "Oats", grams = 160, portionOrigin = "measured", kcal = 375 } };
        for (var i = 0; i < 13; i++)
        {
            var input = Entry(i == 0 ? preparation : Guid.NewGuid(), "journal.recipe", 1,
                new { name = $"Fixture 20% batch {i}", servings = 4, ingredients, method = "Private preparation notes" });
            (await http.PostAsJsonAsync("entries", input)).EnsureSuccessStatusCode();
        }
        async Task<RecipePage> Search(RecipeQuery query)
        {
            using var response = await http.PostAsJsonAsync("recipes/search", query);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<RecipePage>())!;
        }
        var first = await Search(new("20% BATCH"));
        var last = first.Recipes.Last();
        var next = await Search(new("20% BATCH", last.ObservedAt, last.Id));
        if (first.Recipes.Length != 12 || !first.HasMore || next.HasMore || next.Recipes.Length != 1
            || first.Recipes.Concat(next.Recipes).Select(r => r.Id).Distinct().Count() != 13
            || (await Search(new("20_ batch"))).Recipes.Length != 0)
            throw new Exception("Recipe search must page through tied preparation times and treat names literally.");
        var source = await http.GetFromJsonAsync<RecipeBatch>("recipes/" + preparation);
        var recipe = new { source!.EntryId, source.Name, source.BatchServings, servings = 1.5, source.Ingredients };
        var values = new { name = "Served meal", moment = JournalLabels.Get("Lunch"), recipe,
            ingredients = new[] { new { name = "Oats", grams = 60, portionOrigin = "estimated", kcal = 375 } } };
        var portion = Entry(meal, "meal", 2, values);
        (await http.PostAsJsonAsync("entries", portion)).EnsureSuccessStatusCode();
        (await http.PostAsJsonAsync("entries", portion)).EnsureSuccessStatusCode();
        originalMeal = JsonSerializer.SerializeToElement(values, JsonSerializerOptions.Web);
        if ((await http.GetAsync("recipes/" + meal)).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("A consumed meal must not be offered as a prepared batch.");
    }

    public async Task VerifyRestored(HttpClient http)
    {
        var entries = await http.GetFromJsonAsync<JsonElement>("entries?day=2009-05-01");
        var saved = entries.EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == meal);
        var batch = await http.GetFromJsonAsync<RecipeBatch>("recipes/" + preparation);
        if (!JsonElement.DeepEquals(saved.GetProperty("values"), originalMeal)
            || !JsonElement.DeepEquals(batch!.Ingredients, originalMeal.GetProperty("recipe").GetProperty("ingredients")))
            throw new Exception("Archive restoration must preserve both prepared and consumed amounts.");
        Console.WriteLine("OK recipe search, tied cursors, idempotent meal portions and recipe archive recovery");
    }
}
