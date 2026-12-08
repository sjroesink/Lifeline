using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Life;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;

static class McpHttpChecks
{
    const string Issuer = "https://issuer.example.test",
        Resource = "https://lifeline.example.test/mcp";

    sealed class Discovery(RSA rsa) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage req,
            CancellationToken ct
        )
        {
            var key = rsa.ExportParameters(false);
            object body = req.RequestUri!.AbsoluteUri switch
            {
                Issuer + "/.well-known/openid-configuration" => new
                {
                    issuer = Issuer,
                    jwks_uri = Issuer + "/keys",
                },
                Issuer + "/keys" => new
                {
                    keys = new[]
                    {
                        new
                        {
                            kty = "RSA",
                            kid = "fixture",
                            alg = "RS256",
                            n = Base64UrlEncoder.Encode(key.Modulus!),
                            e = Base64UrlEncoder.Encode(key.Exponent!),
                        },
                    },
                },
                _ => throw new Exception("Unexpected issuer metadata request."),
            };
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) }
            );
        }
    }

    internal static async Task Run(NpgsqlDataSource db, TimeZoneInfo zone)
    {
        using var rsa = RSA.Create(2048);
        using var untrustedKey = RSA.Create(2048);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["MCP_ENABLED"] = "true",
                ["MCP_ISSUER"] = Issuer,
                ["MCP_RESOURCE_URL"] = Resource,
                ["MCP_OWNER_SUBJECT"] = "test-owner",
                ["MCP_CLIENT_IDS"] = "first,second",
            }
        );
        builder.Services.AddAuthentication("Cookies").AddCookie("Cookies");
        var access = McpAccess.Configure(builder.Services, builder.Configuration);
        builder.Services.AddSingleton(access);
        builder.Services.AddSingleton<ReportShares>();
        builder.Services.AddSingleton(db);
        builder.Services.AddSingleton(zone);
        builder.Services.AddSingleton<McpRawData>();
        builder.Services.Configure<JwtBearerOptions>("McpBearer", o =>
            o.BackchannelHttpHandler = new Discovery(rsa)
        );
        await using var app = builder.Build();
        access.Map(app);
        app.UseAuthentication();
        app.UseAuthorization();
        ReportShares.Map(app.MapGroup("/api/v1").RequireAuthorization());
        app.MapPost("/fixture-login", async (HttpContext ctx) =>
            await ctx.SignInAsync(
                "Cookies",
                new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "test-owner")], "Cookies"))
            )
        );
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        const string metadata = "/.well-known/oauth-protected-resource/mcp";
        var discovery = await http.GetFromJsonAsync<JsonElement>(metadata);
        if (
            discovery.GetProperty("resource").GetString() != Resource
            || discovery.GetProperty("authorization_servers")[0].GetString() != Issuer
        )
            throw new Exception("Discovery must use the configured public URLs.");
        (await http.PostAsync("/fixture-login", null)).EnsureSuccessStatusCode();
        string Token(
            string scope = McpAccess.Reports,
            string client = "first",
            string audience = Resource,
            string subject = "test-owner",
            int lifetime = 10,
            string type = "at+jwt",
            int age = 0,
            string iss = Issuer,
            bool trusted = true
        )
        {
            var now = DateTime.UtcNow.AddMinutes(-age);
            var descriptor = new SecurityTokenDescriptor
            {
                Issuer = iss,
                Audience = audience,
                Subject = new ClaimsIdentity([
                    new Claim("scope", scope),
                    new Claim("sub", subject),
                    new Claim("client_id", client),
                ]),
                NotBefore = now,
                IssuedAt = now,
                Expires = now.AddMinutes(lifetime),
                TokenType = type,
                SigningCredentials = new SigningCredentials(
                    new RsaSecurityKey(trusted ? rsa : untrustedKey) { KeyId = "fixture" },
                    SecurityAlgorithms.RsaSha256
                ),
            };
            return new JwtSecurityTokenHandler().CreateEncodedJwt(descriptor);
        }
        async Task<HttpResponseMessage> Request(string? token, string? origin = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
            {
                Content = JsonContent.Create(new { }),
            };
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (origin != null)
                request.Headers.Add("Origin", origin);
            return await http.SendAsync(request);
        }
        foreach (
            var token in new string?[]
            {
                null,
                Token(audience: Resource + "/"),
                Token(subject: "different"),
                Token(client: "other"),
                Token(lifetime: 60),
                Token(type: "JWT"),
                Token(trusted: false),
                Token(iss: "https://other.example.test"),
                Token(age: 12),
            }
        )
        {
            using var denied = await Request(token);
            if (
                denied.StatusCode != HttpStatusCode.Unauthorized
                || !denied.Headers.WwwAuthenticate.ToString().Contains(metadata)
            )
                throw new Exception(
                    "Only short owner access tokens issued to this resource and client may reach MCP."
                );
        }
        if (
            (await Request(Token(scope: "other"))).StatusCode != HttpStatusCode.Forbidden
            || (await Request(Token(), "https://other.example.test")).StatusCode
                != HttpStatusCode.Forbidden
        )
            throw new Exception("MCP must enforce report scope and origin restrictions.");
        Task<McpClient> Client(string token) =>
            McpClient.CreateAsync(
                new HttpClientTransport(
                    new HttpClientTransportOptions
                    {
                        Endpoint = new Uri(http.BaseAddress!, "/mcp"),
                        TransportMode = HttpTransportMode.StreamableHttp,
                        AdditionalHeaders = new Dictionary<string, string>
                        {
                            { "Authorization", "Bearer " + token },
                        },
                    }
                )
            );
        await using var aggregated = await Client(Token());
        var tools = await aggregated.ListToolsAsync();
        if (tools.Count != 9 || tools.Any(t => t.Name is "get_series" or "search_events" or WorkoutReports.ToolName))
            throw new Exception("Aggregate-only clients must discover only aggregate reports.");
        if ((await aggregated.CallToolAsync("list_raw_datasets", new Dictionary<string, object?>())).IsError != true)
            throw new Exception("An aggregate-only OAuth token must not read raw data.");
        await using var rawClient = await Client(Token(scope: "lifeline.reports lifeline.raw"));
        var rawTools = await rawClient.ListToolsAsync();
        var rawCatalog = await rawClient.CallToolAsync("list_raw_datasets", new Dictionary<string, object?>());
        if (rawTools.Count != 12 || !rawTools.Any(tool => tool.Name == "read_raw_rows" && tool.ProtocolTool.Annotations?.ReadOnlyHint == true)
            || rawCatalog.IsError == true || !((TextContentBlock)rawCatalog.Content.Single()).Text.Contains("raw_records"))
            throw new Exception("The raw OAuth scope must discover and execute only the advertised raw readers.");
        if (tools.Single(t => t.Name == "compare_periods").Description?.Contains("matched symptom and control windows") != true)
            throw new Exception("Private HTTP clients must be able to discover matched food comparisons.");
        await using var detailed = await Client(
            Token(
                scope: "lifeline.reports lifeline.series lifeline.journal lifeline.notes",
                client: "second"
            )
        );
        if ((await detailed.ListToolsAsync()).Count != 12)
            throw new Exception(
                "The scoped client could not discover the approved report classes."
            );
        async Task<string> Grant(string tool, string client, object preview)
        {
            var result = await http.PostAsJsonAsync(
                "/api/v1/shares",
                new
                {
                    tool,
                    client,
                    result = preview,
                }
            );
            result.EnsureSuccessStatusCode();
            return (await result.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("grant")
                .GetString()!;
        }
        const string fixtureSource = "00000000-0000-4000-8000-000000000033";
        var coverage = new { tool = "get_coverage", selection = $"/connections/{fixtureSource}/coverage/summary?from=2024-01-01&to=2024-01-07", result = new
        {
            method = "import-window-coverage-v1", source = fixtureSource, zone = "Europe/Amsterdam", from = "2024-01-01", to = "2024-01-07", days = 7,
            counts = new { populated = 1, empty = 0, unsupported = 0, unimported = 6, excluded = 0 },
            datasets = new[] { new { dataset = "history", populated = 1, empty = 0, unsupported = 0, records = 11 } },
        } };
        var series = new { tool = "get_series", selection = $"/series/{fixtureSource}/points?metric=environment&unit=ppm&day=2024-01-01&dataset=history", page = 1,
            result = new[] { new SeriesReading(new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc), "history", 21, null, "ppm") } };
        var coverageWithNotes = JsonSerializer.SerializeToNode(coverage, Database.Json)!;
        coverageWithNotes["result"]!["events"] = new System.Text.Json.Nodes.JsonArray("Fixture note");
        foreach (var (tool, raw) in new (string, object)[] {
            ("get_coverage", coverageWithNotes),
            ("get_series", new { series.tool, series.selection, series.page, result = new[] {
                new { at = "2024-01-01T10:00:00Z", dataset = "history", value = 21, state = (string?)null, unit = "ppm", note = "Fixture note" },
            } }),
            ("list_metrics", new { tool = "list_metrics", selection = "/metrics", result = new[] {
                new { source = fixtureSource, label = "Fixture", metric = "environment", unit = "ppm", first = "2024-01-01", last = "2024-01-07", value = 21 },
            } }),
        })
        {
            using var refused = await http.PostAsJsonAsync("/api/v1/shares", new { tool, client = "first", result = raw });
            if (refused.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A catalog, coverage or series grant cannot carry another type of data.");
        }
        var grant = await Grant("get_coverage", "first", coverage);
        var args = new Dictionary<string, object?> { { "grant", grant } };
        if (
            (
                await http.PostAsJsonAsync(
                    "/api/v1/shares/redeem",
                    new { tool = "get_coverage", grant }
                )
            ).StatusCode != HttpStatusCode.NotFound
            || (await detailed.CallToolAsync("get_coverage", args)).IsError != true
        )
            throw new Exception(
                "A grant must stay bound to the chosen transport and OAuth client."
            );
        var released = await aggregated.CallToolAsync("get_coverage", args);
        if (
            released.IsError == true
            || !JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(((TextContentBlock)released.Content.Single()).Text),
                JsonSerializer.SerializeToElement(coverage, Database.Json))
            || (await aggregated.CallToolAsync("get_coverage", args)).IsError != true
        )
            throw new Exception("MCP must release the exact approved result once.");
        const string patternTool = "summarize_patterns";
        if (tools.Single(t => t.Name == patternTool).ProtocolTool.Annotations?.ReadOnlyHint != true)
            throw new Exception("Pattern reports must be discoverable with the read-only aggregate scope.");
        var pattern = new { tool = patternTool, selection = "series-pattern", result = new
        {
            method = "series-calendar-median-v1", source = "Fixture", dataset = "history", metric = "environment", unit = "ppm",
            from = "2024-01-01", to = "2024-01-07", zone = "Europe/Amsterdam", minimumDays = 5, band = 0,
            cells = Enumerable.Range(1, 7).Select(day => new SeriesPatternCell(day, 0, 1, 0, 0, null, null, null)).ToArray(),
        } };
        args["grant"] = await Grant(patternTool, "first", pattern);
        if ((await detailed.CallToolAsync(patternTool, args)).IsError != true)
            throw new Exception("A pattern grant must stay bound to the approved HTTP client.");
        var releasedPattern = await aggregated.CallToolAsync(patternTool, args);
        if (releasedPattern.IsError == true
            || !JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(((TextContentBlock)releasedPattern.Content.Single()).Text),
                JsonSerializer.SerializeToElement(pattern, Database.Json))
            || (await aggregated.CallToolAsync(patternTool, args)).IsError != true)
            throw new Exception("The weekday pattern must match the one-time reviewed aggregate release.");
        const string calendarTool = CalendarShare.ToolName;
        if (tools.Single(t => t.Name == calendarTool).ProtocolTool.Annotations?.ReadOnlyHint != true)
            throw new Exception("The calendar report must be discoverable with the read-only aggregate scope.");
        var calendar = new { tool = calendarTool, selection = "series-calendar", result = new
        {
            method = CalendarShare.Method, source = "Fixture", dataset = "history", metric = "environment", unit = "ppm",
            from = "2024-12-29", to = "2025-01-05", groupBy = "week", minimumDays = CalendarShare.MinimumDays,
            buckets = new[] {
                new { from = "2024-12-29", to = "2024-12-29", possible = 1, reported = 1, excluded = 0, median = (double?)null },
                new { from = "2024-12-30", to = "2025-01-05", possible = 7, reported = 5, excluded = 1, median = (double?)412 },
            },
        } };
        args["grant"] = await Grant(calendarTool, "first", calendar);
        if ((await detailed.CallToolAsync(calendarTool, args)).IsError != true
            || (await aggregated.CallToolAsync(patternTool, args)).IsError != true)
            throw new Exception("A calendar grant must stay bound to the approved HTTP client and tool.");
        var releasedCalendar = await aggregated.CallToolAsync(calendarTool, args);
        if (releasedCalendar.IsError == true
            || !JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(((TextContentBlock)releasedCalendar.Content.Single()).Text),
                JsonSerializer.SerializeToElement(calendar, Database.Json))
            || (await aggregated.CallToolAsync(calendarTool, args)).IsError != true)
            throw new Exception("The calendar result must match the one-time reviewed aggregate release.");
        const string correlationTool = "compute_correlation";
        if (tools.Single(t => t.Name == correlationTool).ProtocolTool.Annotations?.ReadOnlyHint != true)
            throw new Exception("Correlation reports must be discoverable with the read-only aggregate scope.");
        var correlation = new { tool = correlationTool, selection = "series-correlation", result = new
        {
            x = "Fixture journal amount", y = "Fixture sleep", from = "2024-01-01", end = "2024-01-07",
            lag = 1, zone = "Europe/Amsterdam", method = Correlations.JournalMethod, n = 5, missing = 1,
            rho = -0.8, interval = (object?)null,
        } };
        var adjustedCorrelation = new { tool = correlationTool, selection = "series-correlation", result = new
        {
            x = "Fixture journal amount", y = "Fixture sleep", from = "2024-01-01", end = "2024-01-15",
            lag = 1, zone = "Europe/Amsterdam", method = Correlations.JournalMethod, n = 13, missing = 1,
            rho = -0.8, interval = (object?)null,
            adjustment = new
            {
                method = Correlations.AdjustmentMethod, control = "Fixture temperature", onOutcomeDay = true,
                n = 12, missingControl = 1, minimumPairs = Correlations.MinimumAdjustedPairs, unadjustedRho = -0.6, adjustedRho = -0.2,
            },
        } };
        foreach (var preview in new object[] { correlation, adjustedCorrelation })
        {
            args["grant"] = await Grant(correlationTool, "first", preview);
            if ((await detailed.CallToolAsync(correlationTool, args)).IsError != true
                || (await aggregated.CallToolAsync("get_coverage", args)).IsError != true)
                throw new Exception("A correlation release must remain bound to its tool and recipient.");
            var releasedCorrelation = await aggregated.CallToolAsync(correlationTool, args);
            if (releasedCorrelation.IsError == true
                || !JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(((TextContentBlock)releasedCorrelation.Content.Single()).Text),
                    JsonSerializer.SerializeToElement(preview, Database.Json))
                || (await aggregated.CallToolAsync(correlationTool, args)).IsError != true)
                throw new Exception("The approved correlation summary must be delivered once, without an added payload.");
        }
        const string periodTool = PeriodComparisonShare.ToolName;
        if (tools.Single(t => t.Name == periodTool).ProtocolTool.Annotations?.ReadOnlyHint != true)
            throw new Exception("Journal comparisons must be discoverable with the read-only aggregate scope.");
        var journal = new { tool = periodTool, selection = "journal-periods", result = new
        {
            method = PeriodReports.JournalMethod, zone = "Europe/Amsterdam", minimumDays = 5,
            label = "Fixture energy", aggregation = "median", unit = "score",
            selected = new { from = "2024-01-08", to = "2024-01-14", days = 7, n = 6, missing = 1, median = 4, mean = 3.75 },
            reference = new { from = "2024-01-01", to = "2024-01-07", days = 7, n = 5, missing = 2, median = 2, mean = 2.25 },
            medianChange = 2,
        } };
        var journalJson = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(journal, Database.Json))!;
        foreach (var invalid in new Action<System.Text.Json.Nodes.JsonNode>[] {
            value => value["result"]!["selected"]!["events"] = new System.Text.Json.Nodes.JsonArray(),
            value => value["result"]!["reference"]!["missing"] = 0,
            value => value["result"]!["medianChange"] = -2,
            value => value["result"]!["reference"]!["to"] = "2024-01-08",
            value => value["selection"] = "arbitrary",
            value => value["selection"] = "/analyses/periods?from=2024-01-01&to=2024-01-08&referenceFrom=2024-01-02&unexpected=1",
        })
        {
            var malformed = journalJson.DeepClone();
            invalid(malformed);
            using var refused = await http.PostAsJsonAsync("/api/v1/shares", new { tool = periodTool, client = "first", result = malformed });
            if (refused.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A comparison grant may contain only one coherent allowlisted aggregate.");
        }
        args["grant"] = await Grant(periodTool, "first", journal);
        if ((await detailed.CallToolAsync(periodTool, args)).IsError != true
            || (await aggregated.CallToolAsync(correlationTool, args)).IsError != true)
            throw new Exception("A journal period grant is bound to the selected tool and recipient.");
        var releasedJournal = await aggregated.CallToolAsync(periodTool, args);
        if (releasedJournal.IsError == true
            || !JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(((TextContentBlock)releasedJournal.Content.Single()).Text),
                JsonSerializer.SerializeToElement(journal, Database.Json))
            || (await aggregated.CallToolAsync(periodTool, args)).IsError != true)
            throw new Exception("An aggregate client receives only the approved journal comparison, once.");
        args["grant"] = await Grant("get_series", "first", series);
        if ((await aggregated.CallToolAsync("get_series", args)).IsError != true)
            throw new Exception("A grant cannot widen the client's token scopes.");
        var events = new { tool = "search_events", selection = "/entries/search", page = 1, result = new
        {
            from = "2024-01-01", to = "2024-01-07", zone = "Europe/Amsterdam", type = "note", textFiltered = false,
            includeValues = true, events = new[] { new { id = fixtureSource, type = "note", typeVersion = 1, label = "Fixture note",
                observedAt = "2024-01-01T10:00:00Z", zone = "Europe/Amsterdam", values = new { text = "Fixture approved text" }, valuesTooLarge = false } },
        } };
        await using var seriesOnly = await Client(Token(scope: "lifeline.reports lifeline.series", client: "second"));
        const string workoutTool = WorkoutReports.ToolName;
        var workouts = new { tool = workoutTool, selection = "workouts", result = WorkoutChecks.Sample };
        args["grant"] = await Grant(workoutTool, "second", workouts);
        if ((await aggregated.CallToolAsync(workoutTool, args)).IsError != true
            || (await seriesOnly.CallToolAsync("get_series", args)).IsError != true)
            throw new Exception("Workout shares require the configured recipient, measurement scope and matching tool.");
        var releasedWorkouts = await seriesOnly.CallToolAsync(workoutTool, args);
        if (releasedWorkouts.IsError == true
            || !JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(((TextContentBlock)releasedWorkouts.Content.Single()).Text),
                JsonSerializer.SerializeToElement(workouts, Database.Json))
            || (await seriesOnly.CallToolAsync(workoutTool, args)).IsError != true)
            throw new Exception("The series scope permits exactly the reviewed workout report once.");
        args["grant"] = await Grant("search_events", "second", events);
        if ((await seriesOnly.CallToolAsync("search_events", args)).IsError != true)
            throw new Exception("A client with the measurement scope cannot redeem a journal page for the same recipient.");
        var releasedEvents = await detailed.CallToolAsync("search_events", args);
        if (releasedEvents.IsError == true || !JsonElement.DeepEquals(
            JsonSerializer.Deserialize<JsonElement>(((TextContentBlock)releasedEvents.Content.Single()).Text),
            JsonSerializer.SerializeToElement(events, Database.Json)))
            throw new Exception("The journal and notes scopes permit exactly the approved event page.");
        args["grant"] = await Grant("get_series", "second", series);
        (await http.PostAsync("/api/v1/shares/revoke", null)).EnsureSuccessStatusCode();
        if ((await detailed.CallToolAsync("get_series", args)).IsError != true)
            throw new Exception("Revoked grants must stop working immediately.");
        Console.WriteLine(
            "OK Streamable HTTP MCP discovery, OIDC signing keys, resource and owner validation, client scopes, exact single-use grants and revocation"
        );
    }
}
