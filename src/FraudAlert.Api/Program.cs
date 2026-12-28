using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using FraudAlert.Api;
using FraudAlert.Api.Endpoints;
using FraudAlert.Api.Security;
using FraudAlert.Infrastructure;
using FraudAlert.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 32 * 1024;
});

if (!builder.Environment.IsDevelopment())
{
    builder.Logging.ClearProviders().AddJsonConsole();
}

builder.Services.AddFraudAlert(builder.Configuration);
builder.Services.AddProblemDetails();
builder.Services.AddValidation();
// Development would otherwise answer unreadable input with 500 instead of 400.
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);
builder.Services.AddOpenApi(o => o.AddDocumentTransformer<ApiKeyDocumentTransformer>());
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.RespectNullableAnnotations = true;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
});
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

builder.Services.AddOptions<ApiClientOptions>().BindConfiguration(ApiClientOptions.Section)
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddAuthentication(ApiKeyAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, null);
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Score, p => p.RequireRole(Roles.Scorer))
    .AddPolicy(Policies.Review, p => p.RequireRole(Roles.Analyst, Roles.Admin))
    .AddPolicy(Policies.Administer, p => p.RequireRole(Roles.Admin))
    .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser().Build());

var permitsPerSecond = builder.Configuration.GetValue("RateLimit:PermitsPerSecond", 200);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        RateLimitPartition.GetFixedWindowLimiter(
            http.User.Identity?.Name ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitsPerSecond,
                Window = TimeSpan.FromSeconds(1),
            }));
});

var app = builder.Build();

if (args.Contains("--migrate"))
{
    // A separate step, so the running service needs no right to change the schema.
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<FraudDbContext>().Database.MigrateAsync();
    return;
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapHealthChecks("/health/live", new() { Predicate = _ => false }).AllowAnonymous().DisableRateLimiting();
app.MapHealthChecks("/health/ready", new() { Predicate = c => c.Tags.Contains("ready") })
    .AllowAnonymous().DisableRateLimiting();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference("/docs").AllowAnonymous();
}

var api = app.MapGroup("/api/v1").ProducesProblem(StatusCodes.Status401Unauthorized)
    .ProducesProblem(StatusCodes.Status403Forbidden);
api.MapScoring();
api.MapAlerts();
api.MapRules();
api.MapBlocklist();

await app.RunAsync();
