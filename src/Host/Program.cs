using System.Security.Claims;
using System.Threading.RateLimiting;
using Dapper;
using Life;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Npgsql;

var garminProbe = args.FirstOrDefault() == "garmin-probe";
var builder = WebApplication.CreateBuilder(garminProbe ? [] : args);
var config = builder.Configuration;
var zone = TimeZoneInfo.FindSystemTimeZoneById(config["LIFE_ZONE"] ?? "Europe/Amsterdam");
var inlineConnection = config.GetConnectionString("Database");
var connection = inlineConnection
    ?? new NpgsqlConnectionStringBuilder
    {
        Host = config["PGHOST"] ?? "localhost",
        Database = "life",
        Username = "life",
        Password = config["POSTGRES_PASSWORD"]
            ?? throw new InvalidOperationException("Set POSTGRES_PASSWORD."),
    }.ConnectionString;
builder.Services.AddSingleton(NpgsqlDataSource.Create(connection));
builder.Services.AddSingleton(zone);
var keyDirectory = config["KEY_DIRECTORY"] ?? Path.Combine(AppContext.BaseDirectory, "keys");
var protection = builder
    .Services.AddDataProtection()
    .SetApplicationName("Life")
    .PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
builder
    .Services.AddHttpClient("sources", client => client.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
builder.Services.AddSingleton<SourceReader>();
if (garminProbe)
{
    protection.DisableAutomaticKeyGeneration();
    builder.Logging.ClearProviders();
    await using var probe = builder.Build();
    Environment.ExitCode = await GarminTrial.Run(args, probe.Services);
    return;
}
Directory.CreateDirectory(keyDirectory);
var ownerPassword = config["OWNER_PASSWORD"]
    ?? throw new InvalidOperationException("Set OWNER_PASSWORD.");
if (ownerPassword.Length < 12)
    throw new InvalidOperationException("OWNER_PASSWORD must contain at least 12 characters.");
builder
    .Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "Life.Session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = config.GetValue<bool>("LOCAL_HTTP")
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.Events.OnRedirectToLogin = ctx =>
        {
            ctx.Response.StatusCode = 401;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = ctx =>
        {
            ctx.Response.StatusCode = 403;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();
ApiContract.Configure(builder.Services);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddFixedWindowLimiter("device-pairing", rule =>
    {
        rule.PermitLimit = 12;
        rule.Window = TimeSpan.FromMinutes(1);
        rule.QueueLimit = 0;
    });
    options.AddFixedWindowLimiter("signin", rule =>
    {
        rule.PermitLimit = 12;
        rule.Window = TimeSpan.FromMinutes(2);
        rule.QueueLimit = 0;
    });
});
builder
    .Services.AddHttpClient("drafts", client => client.Timeout = TimeSpan.FromMinutes(3))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<Privacy>();
builder.Services.AddSingleton<ReportShares>();
builder.Services.AddSingleton<McpRawData>();
var mcp = McpAccess.Configure(builder.Services, config);
builder.Services.AddSingleton(mcp);
builder.Services.AddHostedService<SyncWorker>();
builder.Services.AddHostedService<HomeLiveWorker>();
var app = builder.Build();
var db = app.Services.GetRequiredService<NpgsqlDataSource>();
await Database.Initialize(db);
await app.Services.GetRequiredService<Privacy>().Reapply(db);
app.Use(
    async (ctx, next) =>
    {
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        ctx.Response.Headers["Content-Security-Policy"] =
            "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; media-src 'self' blob:; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
        if (ctx.Request.Path.StartsWithSegments("/api"))
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (
                !HttpMethods.IsGet(ctx.Request.Method)
                && ctx.Request.Headers["X-Life-Request"] != "1"
            )
            {
                ctx.Response.StatusCode = 403;
                return;
            }
        }
        try
        {
            await next();
        }
        catch (ArgumentException e) when (!ctx.Response.HasStarted)
        {
            ctx.Response.StatusCode = 400;
            await ctx.Response.WriteAsJsonAsync(new { error = e.Message });
        }
    }
);
app.UseDefaultFiles();
app.UseStaticFiles();
mcp.Map(app);
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
var hasher = new PasswordHasher<string>();
var hash = hasher.HashPassword("owner", ownerPassword);
app.MapPost("/api/v1/login", async (Login input, HttpContext ctx) =>
    {
        if (
            input.Password is null
            || input.Password.Length > 1024
            || hasher.VerifyHashedPassword("owner", hash, input.Password)
                == PasswordVerificationResult.Failed
        )
            return Results.Unauthorized();
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "owner")],
            CookieAuthenticationDefaults.AuthenticationScheme
        );
        await ctx.SignInAsync(
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true }
        );
        return Results.NoContent();
    })
    .RequireRateLimiting("signin")
    .Produces(204).Produces(401).Produces(429);
app.MapOpenApi("/api/v1/openapi/{documentName}.json").RequireAuthorization();
var api = app.MapGroup("/api/v1").RequireAuthorization();
api.MapGet("/mcp/clients", () => mcp.Clients);
api.MapGet("/session", () => new OwnerSession("owner", zone.Id));
api.MapGet("/maintenance/backup-status", async (NpgsqlDataSource database, CancellationToken ct) =>
{
    await using var connection = await database.OpenConnectionAsync(ct);
    return await connection.QuerySingleAsync<BackupStatus>(new CommandDefinition("""
        SELECT now() AS CheckedAt,last_backup_at AS LastBackupAt,last_verified_restore_at AS LastVerifiedRestoreAt,
            verified_snapshot_at AS VerifiedSnapshotAt FROM maintenance_status WHERE singleton
        """, cancellationToken: ct));
});
api.MapPost("/logout", async (HttpContext ctx) =>
{
    await ctx.SignOutAsync();
    return Results.NoContent();
}).Produces(204);
Journal.Map(api);
MobileDevices.Map(api, app);
Sources.Map(api);
GarminFiles.Map(api);
GoogleTimelineImport.Map(api);
LocationTimeline.Map(api);
Analysis.Map(api);
WorkoutReports.Map(api);
NightCorrections.Map(api);
Statistics.Map(api);
JournalAnalyses.Map(api);
Privacy.Map(api);
DraftAssistant.Map(api);
QuestionPlanner.Map(api);
Dictation.Map(api);
ReportShares.Map(api);
McpRawCredentials.Map(api);
PortableArchive.Map(api);
app.MapGet("/health/ready", async () =>
{
    await using var c = await db.OpenConnectionAsync();
    return await c.ExecuteScalarAsync<int>("SELECT 1") == 1
        ? Results.Ok()
        : Results.StatusCode(503);
});
app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapFallbackToFile("index.html");
app.Run();

record Login(string Password);
