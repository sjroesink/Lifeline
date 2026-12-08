using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;

namespace Life;

sealed record McpAccess(Uri? Resource, string[] Clients)
{
    const string Scheme = "McpBearer";
    internal const string Reports = "lifeline.reports";
    static readonly string[] Scopes =
    [
        Reports,
        "lifeline.series",
        "lifeline.journal",
        "lifeline.notes",
        McpRawData.OAuthScope,
    ];
    const string MetadataPath = "/.well-known/oauth-protected-resource/mcp";
    static readonly JsonElement GrantSchema = JsonSerializer.Deserialize<JsonElement>(
        """{"type":"object","properties":{"grant":{"type":"string","minLength":64,"maxLength":64}},"required":["grant"],"additionalProperties":false}"""
    );

    internal static McpAccess Configure(IServiceCollection services, IConfiguration config)
    {
        if (!config.GetValue<bool>("MCP_ENABLED"))
            return new(null, []);
        if (
            !Https(config["MCP_RESOURCE_URL"], out var resource)
            || resource.AbsolutePath != "/mcp"
            || !Https(config["MCP_ISSUER"], out _)
        )
            throw new InvalidOperationException(
                "Set an HTTPS MCP_RESOURCE_URL ending in /mcp and an HTTPS MCP_ISSUER."
            );
        var issuer = config["MCP_ISSUER"]!;
        var owner = config["MCP_OWNER_SUBJECT"];
        var clients = (config["MCP_CLIENT_IDS"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct()
            .ToArray();
        if (string.IsNullOrWhiteSpace(owner) || clients.Length == 0)
            throw new InvalidOperationException(
                "Set MCP_OWNER_SUBJECT and at least one pre-registered MCP_CLIENT_IDS value."
            );
        var metadata = new Uri(resource, MetadataPath).AbsoluteUri;
        services
            .AddAuthentication()
            .AddJwtBearer(Scheme, options =>
            {
                options.Authority = issuer;
                options.MapInboundClaims = false;
                options.IncludeErrorDetails = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidAudience = resource.AbsoluteUri,
                    ValidIssuer = issuer,
                    ValidTypes = ["at+jwt", "application/at+jwt"],
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    IgnoreTrailingSlashWhenValidatingAudience = false,
                    ClockSkew = TimeSpan.FromSeconds(30),
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = ctx =>
                    {
                        var user = ctx.Principal!;
                        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        if (
                            user.FindFirstValue("sub") != owner
                            || !clients.Contains(user.FindFirstValue("client_id"))
                            || !long.TryParse(user.FindFirstValue("iat"), out var issued)
                            || !long.TryParse(user.FindFirstValue("exp"), out var expires)
                            || issued > now + 30
                            || issued < now - 930
                            || expires <= issued
                            || expires > issued + 900
                        )
                            ctx.Fail("Invalid MCP access token.");
                        return Task.CompletedTask;
                    },
                    OnChallenge = ctx =>
                    {
                        ctx.HandleResponse();
                        ctx.Response.StatusCode = 401;
                        ctx.Response.Headers.WWWAuthenticate =
                            $"Bearer resource_metadata=\"{metadata}\", scope=\"{Reports}\"";
                        return Task.CompletedTask;
                    },
                    OnForbidden = ctx =>
                    {
                        ctx.Response.Headers.WWWAuthenticate =
                            $"Bearer error=\"insufficient_scope\", scope=\"{Reports}\", resource_metadata=\"{metadata}\"";
                        return Task.CompletedTask;
                    },
                };
            });
        services
            .AddAuthorizationBuilder()
            .AddPolicy(Scheme, p =>
                p.AddAuthenticationSchemes(Scheme)
                    .RequireAuthenticatedUser()
                    .RequireAssertion(c => HasScope(c.User, Reports))
            );
        services
            .AddMcpServer(o =>
                o.ServerInfo = new Implementation { Name = "Lifeline", Version = "1.0" }
            )
            .WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateless)
            .WithListToolsHandler(
                (ctx, ct) =>
                    ValueTask.FromResult(
                        new ListToolsResult
                        {
                            Tools = ReportShares
                                .Tools.Where(tool => Allowed(ctx.User, tool.Key))
                                .Select(tool => new Tool
                                {
                                    Name = tool.Key,
                                    Description = tool.Value + " The owner reviews the exact result in Lifeline and issues a single-use grant.",
                                    InputSchema = GrantSchema,
                                    Annotations = new ToolAnnotations
                                    {
                                        ReadOnlyHint = true,
                                        OpenWorldHint = false,
                                        DestructiveHint = false,
                                    },
                                })
                                .Concat(HasScope(ctx.User, McpRawData.OAuthScope) ? McpRawData.Tools.Values : [])
                                .ToList(),
                        }
                    )
            )
            .WithCallToolHandler(
                async (ctx, ct) =>
                {
                    var name = ctx.Params?.Name;
                    string? json = null;
                    if (McpRawData.IsTool(name))
                    {
                        if (!HasScope(ctx.User, McpRawData.OAuthScope))
                            return Result(null);
                        try
                        {
                            var arguments = JsonSerializer.SerializeToElement(ctx.Params!.Arguments ?? new Dictionary<string, JsonElement>());
                            var result = await ctx.Services!.GetRequiredService<McpRawData>().Execute(name!, arguments, ct);
                            return Result(JsonSerializer.Serialize(result, Database.Json));
                        }
                        catch (ArgumentException error) { return Result(null, error.Message); }
                    }
                    if (
                        name != null
                        && ReportShares.Tools.ContainsKey(name)
                        && Allowed(ctx.User, name)
                        && ctx.User?.FindFirstValue("client_id") is string client
                        && ctx.Params!.Arguments is { Count: 1 } args
                        && args.TryGetValue("grant", out var grant)
                        && grant.ValueKind == JsonValueKind.String
                    )
                        json = ctx.Services!.GetRequiredService<ReportShares>()
                            .Redeem(name, grant.GetString(), client);
                    return Result(json);
                }
            );
        return new(resource, clients);
    }

    static CallToolResult Result(string? json, string? error = null) => new()
    {
        IsError = json == null,
        Content = [new TextContentBlock { Text = json ?? error ?? "This report is unavailable for this client, scope or grant." }],
    };

    static bool Https(
        string? value,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri
    ) =>
        Uri.TryCreate(value, UriKind.Absolute, out uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.UserInfo.Length == 0
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0;

    static bool HasScope(ClaimsPrincipal? user, string scope) =>
        user?.FindAll("scope")
            .Any(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(scope))
        == true;

    static bool Allowed(ClaimsPrincipal? user, string tool) =>
        HasScope(user, Reports)
        && (
            tool switch
            {
                "get_series" or WorkoutReports.ToolName => HasScope(user, "lifeline.series"),
                "search_events" => HasScope(user, "lifeline.journal")
                    && HasScope(user, "lifeline.notes"),
                _ => true,
            }
        );

    internal void Map(WebApplication app)
    {
        if (Resource == null)
        {
            app.Map("/mcp", () => Results.NotFound());
            app.MapGet(MetadataPath, () => Results.NotFound());
            return;
        }
        var origin = Resource.GetLeftPart(UriPartial.Authority);
        app.Use(
            async (ctx, next) =>
            {
                if (ctx.Request.Path.StartsWithSegments("/mcp"))
                {
                    ctx.Response.Headers.CacheControl = "no-store";
                    if (
                        ctx.Request.Headers.TryGetValue("Origin", out var supplied)
                        && supplied.ToString() != origin
                    )
                    {
                        ctx.Response.StatusCode = 403;
                        return;
                    }
                }
                await next();
            }
        );
        app.MapGet(MetadataPath, () =>
                Results.Ok(
                    new
                    {
                        resource = Resource.AbsoluteUri,
                        authorization_servers = new[] { app.Configuration["MCP_ISSUER"] },
                        scopes_supported = Scopes,
                        bearer_methods_supported = new[] { "header" },
                    }
                )
            )
            .AllowAnonymous();
        app.MapMcp("/mcp").RequireAuthorization(Scheme);
    }
}
