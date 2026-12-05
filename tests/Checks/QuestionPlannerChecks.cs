using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Life;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

static class QuestionPlannerChecks
{
    private sealed class Model : HttpMessageHandler
    {
        internal List<JsonElement> Requests { get; } = [];
        internal string Output { get; set; } = """{"choice":1,"operation":"mean"}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.RequestUri?.AbsoluteUri != "http://model.example.test/api/chat" || req.Headers.Contains("x-goog-api-key"))
                throw new Exception("Question planner called an unexpected model endpoint.");
            Requests.Add(await req.Content!.ReadFromJsonAsync<JsonElement>(ct));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { message = new { content = Output } }) };
        }
    }

    internal static async Task Run()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OLLAMA_URL"] = "http://model.example.test",
            ["OLLAMA_MODEL"] = "local-fixture",
            ["GEMINI_KEY"] = "unused-fixture",
        });
        var model = new Model();
        builder.Services.AddHttpClient("drafts").ConfigurePrimaryHttpMessageHandler(() => model);
        await using var app = builder.Build();
        QuestionPlanner.Map(app.MapGroup("/api/v1"));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/v1/") };
        const string endpoint = "ai/question-plan";
        var input = new QuestionPlanRequest("Hoe warm was het typisch in het testatelier?", ["Hall", "Test atelier temperature"]);
        if ((await http.GetFromJsonAsync<QuestionPlanAvailability>(endpoint))?.Available != true || model.Requests.Count != 0)
            throw new Exception("Availability must not send a model request.");
        using (var response = await http.PostAsJsonAsync(endpoint, input))
        {
            var proposal = await response.Content.ReadFromJsonAsync<QuestionPlan>();
            var payload = model.Requests.Single();
            using var userMessage = JsonDocument.Parse(payload.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var promptData = userMessage.RootElement;
            if (proposal != new QuestionPlan(1, "mean") || payload.GetProperty("model").GetString() != "local-fixture"
                || !promptData.EnumerateObject().Select(property => property.Name).SequenceEqual(["question", "candidates"])
                || promptData.GetProperty("question").GetString() != input.Question
                || !promptData.GetProperty("candidates").EnumerateArray().Select(label => label.GetString()).SequenceEqual(input.Candidates))
                throw new Exception("The planner did not keep the payload and returned selection within the expected schema.");
        }
        using (var response = await http.PostAsJsonAsync(endpoint, input with { Candidates = ["Hall", "hall"] }))
            if (await response.Content.ReadFromJsonAsync<QuestionPlan>() != new QuestionPlan(null, null))
                throw new Exception("An indistinguishable series must remain unselected.");
        model.Output = """{"choice":-1,"operation":"none"}""";
        using (var response = await http.PostAsJsonAsync(endpoint, input))
            if (await response.Content.ReadFromJsonAsync<QuestionPlan>() != new QuestionPlan(null, null))
                throw new Exception("Unsupported questions must remain unselected.");
        foreach (var invalid in new[] { """{"choice":3,"operation":"mean"}""", """{"choice":1,"operation":"sum"}""",
            """{"choice":1,"operation":"mean","sql":"ignored"}""", "invalid" })
        {
            model.Output = invalid;
            using var response = await http.PostAsJsonAsync(endpoint, input);
            if (response.StatusCode != HttpStatusCode.BadGateway)
                throw new Exception("Invalid model proposals must be rejected.");
        }
        const string correlationEndpoint = "ai/correlation-plan";
        var correlationQuestion = new QuestionPlanRequest("Hangen de temperatuur en de HRV twee dagen later samen?", ["Nachtelijke HRV", "Temperatuur testkamer"]);
        model.Output = """{"first":0,"second":1,"firstQuote":"temperatuur","secondQuote":"HRV"}""";
        using (var response = await http.PostAsJsonAsync(correlationEndpoint, correlationQuestion))
        {
            var proposal = await response.Content.ReadFromJsonAsync<CorrelationQuestionPlan>();
            using var prompt = JsonDocument.Parse(model.Requests.Last().GetProperty("messages")[1].GetProperty("content").GetString()!);
            if (proposal != new CorrelationQuestionPlan(1, 0, 2)
                || !prompt.RootElement.EnumerateObject().Select(property => property.Name).SequenceEqual(["question", "candidates"]))
                throw new Exception("Correlation proposals must preserve direction without sharing any measurements.");
        }
        model.Output = """{"first":0,"second":1,"firstQuote":"HRV","secondQuote":"temperatuur"}""";
        using (var response = await http.PostAsJsonAsync(correlationEndpoint, correlationQuestion with { Question = "Hangt HRV samen met de temperatuur van de vorige dag?" }))
            if (await response.Content.ReadFromJsonAsync<CorrelationQuestionPlan>() != new CorrelationQuestionPlan(1, 0, 1))
                throw new Exception("A preceding-day phrase must reorder axes for the calendar-day report.");
        using (var response = await http.PostAsJsonAsync(correlationEndpoint, correlationQuestion with { Question = "Hangen temperatuur en twee dagen later HRV samen?" }))
            if (await response.Content.ReadFromJsonAsync<CorrelationQuestionPlan>() != new CorrelationQuestionPlan(1, 0, 2))
                throw new Exception("A delay before the related measurement must attach to that measurement.");
        using (var response = await http.PostAsJsonAsync(correlationEndpoint, correlationQuestion with { Candidates = ["Test", "test"] }))
            if (await response.Content.ReadFromJsonAsync<CorrelationQuestionPlan>() != new CorrelationQuestionPlan(null, null, null))
                throw new Exception("An indistinguishable correlation axis must remain unselected.");
        model.Output = """{"first":-1,"second":-1,"firstQuote":"","secondQuote":""}""";
        using (var response = await http.PostAsJsonAsync(correlationEndpoint, correlationQuestion))
            if (await response.Content.ReadFromJsonAsync<CorrelationQuestionPlan>() != new CorrelationQuestionPlan(null, null, null))
                throw new Exception("Unsupported correlation questions must remain unselected.");
        foreach (var invalid in new[] { """{"first":1,"second":1,"firstQuote":"temperatuur","secondQuote":"HRV"}""",
            """{"first":1,"second":2,"firstQuote":"temperatuur","secondQuote":"HRV"}""",
            """{"first":-1,"second":0,"firstQuote":"temperatuur","secondQuote":"HRV"}""",
            """{"first":1,"second":0,"firstQuote":"temperatuur","secondQuote":"HRV","rho":1}""" })
        {
            model.Output = invalid;
            using var response = await http.PostAsJsonAsync(correlationEndpoint, correlationQuestion);
            if (response.StatusCode != HttpStatusCode.BadGateway)
                throw new Exception("Invalid correlation proposals must be rejected before calculation.");
        }
        model.Output = """{"first":1,"second":0,"firstQuote":"Fictieve sensor","secondQuote":"HRV"}""";
        using (var unquoted = await http.PostAsJsonAsync(correlationEndpoint, correlationQuestion))
            if (await unquoted.Content.ReadFromJsonAsync<CorrelationQuestionPlan>() != new CorrelationQuestionPlan(null, null, null))
                throw new Exception("An invented source quote must not select a correlation.");
        model.Output = """{"first":1,"second":0,"firstQuote":"Temperatuur testkamer","secondQuote":"Nachtelijke HRV"}""";
        using (var echoed = await http.PostAsJsonAsync(correlationEndpoint, correlationQuestion))
            if (await echoed.Content.ReadFromJsonAsync<CorrelationQuestionPlan>() != new CorrelationQuestionPlan(1, 0, 2))
                throw new Exception("Echoed labels must resolve to distinctive terms in the original question.");
        int calls = model.Requests.Count;
        foreach (var unsupported in new[] { "Veroorzaakt temperatuur een hogere HRV?", "Hangen temperatuur en HRV tien dagen later samen?", "Hoe hangen temperatuur en HRV een week later samen?" })
        {
            using var response = await http.PostAsJsonAsync(correlationEndpoint, correlationQuestion with { Question = unsupported });
            if (await response.Content.ReadFromJsonAsync<CorrelationQuestionPlan>() != new CorrelationQuestionPlan(null, null, null))
                throw new Exception("Unsupported correlation wording must be rejected before inference.");
        }
        using (var oversized = await http.PostAsJsonAsync(endpoint, input with { Candidates = Enumerable.Repeat("Fixture", 25).ToArray() }))
            if (oversized.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("The question planner accepted an oversized catalogue.");
        builder.Configuration["OLLAMA_MODEL"] = "fixture:cloud";
        using var unavailable = await http.PostAsJsonAsync(endpoint, input);
        if (unavailable.StatusCode != HttpStatusCode.ServiceUnavailable || model.Requests.Count != calls)
            throw new Exception("The question planner attempted inference with an invalid request or cloud model.");
    }
}
