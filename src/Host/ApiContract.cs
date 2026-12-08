using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;

namespace Life;

sealed record OwnerSession(string Owner, string Zone);
sealed record BackupStatus(DateTime CheckedAt, DateTime? LastBackupAt, DateTime? LastVerifiedRestoreAt, DateTime? VerifiedSnapshotAt);
sealed record SavedEntry(Guid Id);
[JsonNumberHandling(JsonNumberHandling.Strict)]
sealed record EntryReceipt(int Version);
sealed record GarminAccountStatus(bool Configured);
[JsonNumberHandling(JsonNumberHandling.Strict)]
sealed record SourceStatus(Guid Id, string Kind, string Label, string Entity, bool Paused,
    int IntervalMinutes, DateTime? LastSuccess, DateTime NextRun, string? LastError,
    DateOnly? Oldest, DateOnly StartDay, long Pending, bool LiveEnabled, string LiveStatus, DateTime? LiveReceivedAt,
    string? Attribute, string? UnitAttribute, string? FixedUnit, HomeEntityPeriod[] EarlierEntities,
    long WaitingForArchive, bool SharedHomeCredential);
sealed record HomeEntityPeriod(DateTime Until, string Entity);
sealed record SeriesDescriptor(Guid Source, string Label, string Dataset, string Metric, string Unit,
    DateOnly First, DateOnly Last);
[JsonNumberHandling(JsonNumberHandling.Strict)]
sealed record SeriesDaySummary(DateOnly Day, long Records, long Numeric, double? Minimum,
    double? Median, double? Maximum, int RollingDays, double? RollingMean);
[JsonNumberHandling(JsonNumberHandling.Strict)]
sealed record SeriesTimeBin(DateTimeOffset Start, long Records, long Numeric, double? Mean, double? Minimum, double? Maximum);
[JsonNumberHandling(JsonNumberHandling.Strict)]
sealed record SeriesPeriodSummary(long Records, long Numeric, long DaysWithRecords, long DaysWithNumbers,
    double? Minimum, double? Maximum, double? Mean, double? Median, DateTime? MinimumAt, DateTime? MaximumAt,
    DateTime? LatestAt, double? LatestValue, string? LatestState);
[JsonNumberHandling(JsonNumberHandling.Strict)]
sealed record SeriesPatternCell(int Weekday, int Band, long Possible, long Reported, long Excluded, double? Lower, double? Median, double? Upper);
sealed record SeriesPatternReport(string Method, string Zone, int MinimumDays, SeriesPatternCell[] Cells);
[JsonNumberHandling(JsonNumberHandling.Strict)]
sealed record SeriesCalendarBucket(DateOnly Period, DateOnly From, DateOnly To, int CalendarDays,
    long Possible, long Reported, long Excluded, double? Minimum, double? Median, double? Maximum);
[JsonNumberHandling(JsonNumberHandling.Strict)]
sealed record LegacyReading(DateTime At, double? Value, string? State, string Unit);
[JsonNumberHandling(JsonNumberHandling.Strict)]
sealed record SeriesReading(DateTime At, string Dataset, double? Value, string? State, string Unit);
sealed record MeasurementPage(List<SeriesReading> Points, string? NextCursor);

static class ApiContract
{
    internal static void Configure(IServiceCollection services) => services.AddOpenApi("v1", options =>
    {
        options.ShouldInclude = description =>
            description.RelativePath?.StartsWith("api/v1/", StringComparison.Ordinal) == true;
        options.AddSchemaTransformer((schema, context, _) =>
        {
            // These response-only records serialize numeric readings as JSON numbers, including nullable columns.
            if (context.JsonTypeInfo.Type == typeof(SeriesDaySummary) || context.JsonTypeInfo.Type == typeof(SeriesTimeBin) || context.JsonTypeInfo.Type == typeof(SeriesPeriodSummary) || context.JsonTypeInfo.Type == typeof(SeriesReading)
                || context.JsonTypeInfo.Type == typeof(LegacyReading) || context.JsonTypeInfo.Type == typeof(NightSensorHistory.NightSensorInterval)
                || context.JsonTypeInfo.Type == typeof(SeriesPatternCell) || context.JsonTypeInfo.Type == typeof(HomeComparisonReading)
                || context.JsonTypeInfo.Type == typeof(GarminRecoveryComparisonMetric)
                || context.JsonTypeInfo.Type == typeof(SeriesCalendarBucket)
                || context.JsonTypeInfo.Type == typeof(WorkoutReports.WorkoutSession)
                || context.JsonTypeInfo.Type == typeof(WorkoutReports.WorkoutTotals))
                foreach (var property in schema.Properties!.Values.OfType<OpenApiSchema>().Where(p => p.Format == "double"))
                {
                    property.Type &= ~JsonSchemaType.String;
                    property.Pattern = null;
                }
            return Task.CompletedTask;
        });
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info.Title = "Lifeline owner API";
            document.Info.Version = "v1";
            document.Servers = [new() { Url = "/" }];
            document.AddComponent("OwnerSession", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Cookie, Name = "Life.Session"
            });
            return Task.CompletedTask;
        });
        options.AddOperationTransformer((operation, context, _) =>
        {
            var description = context.Description;
            var metadata = description.ActionDescriptor.EndpointMetadata;
            if (metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any())
            {
                operation.Security = [new() { [new("OwnerSession", context.Document)] = [] }];
                operation.Responses!.TryAdd("401", new OpenApiResponse { Description = "Owner sign-in required." });
            }
            if (description.HttpMethod != "GET")
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(new OpenApiParameter
                {
                    Name = "X-Life-Request", In = ParameterLocation.Header, Required = true,
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [JsonValue.Create("1")!] }
                });
                operation.Responses!.TryAdd("403", new OpenApiResponse { Description = "Request header missing or invalid." });
            }
            return Task.CompletedTask;
        });
    });

    // Both endpoints distinguish a unitless series (unit=) from an omitted filter.
    internal static OpenApiParameter Unit(bool required) => new()
    {
        Name = "unit", In = ParameterLocation.Query, Required = required,
        Description = "An empty string selects readings recorded without a unit.",
        Schema = new OpenApiSchema { Type = JsonSchemaType.String }
    };

    internal static RouteHandlerBuilder WithBinaryBody(this RouteHandlerBuilder route, params string[] mediaTypes) =>
        route.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Content = mediaTypes.ToDictionary(type => type, _ => new OpenApiMediaType
                {
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" }
                })
            };
            return Task.CompletedTask;
        });

    internal static RouteHandlerBuilder WithMatchHeader(this RouteHandlerBuilder route, string description, bool required = true) =>
        route.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = "If-Match", In = ParameterLocation.Header, Required = required,
                Description = description, Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            });
            return Task.CompletedTask;
        });

    internal static RouteHandlerBuilder WithBinaryDownload(this RouteHandlerBuilder route, string mediaType) =>
        route.Produces(200, contentType: mediaType).AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Responses!["200"] = new OpenApiResponse
            {
                Description = "File download.",
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    [mediaType] = new() { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } }
                }
            };
            return Task.CompletedTask;
        });
}
