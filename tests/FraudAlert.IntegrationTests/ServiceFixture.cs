using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FraudAlert.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Testcontainers.PostgreSql;

// The tests share one database, so they run one after another; those about concurrency create their own.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]
[assembly: AssemblyFixture(typeof(FraudAlert.IntegrationTests.ServiceFixture))]

namespace FraudAlert.IntegrationTests;

/// <summary>
/// The real service on a real PostgreSQL. Uses a throw-away container, or the server named in
/// <c>FRAUDALERT_TEST_DATABASE</c>, where it creates (and drops) a database of its own.
/// </summary>
public sealed class ServiceFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _databaseName = $"fraud_test_{Guid.NewGuid():N}";
    private PostgreSqlContainer? _container;
    private string _server = "";

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 3, 10, 11, 0, 0, TimeSpan.Zero));
    public WebhookReceiver Webhook { get; } = new();

    public HttpClient Scorer => ClientFor("scorer-key");
    public HttpClient Analyst => ClientFor("analyst-key");
    public HttpClient OtherAnalyst => ClientFor("analyst2-key");
    public HttpClient Admin => ClientFor("admin-key");
    public HttpClient Anonymous => CreateClient();

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("FRAUDALERT_TEST_DATABASE") is { Length: > 0 } server)
        {
            _server = server;
        }
        else
        {
            _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await _container.StartAsync();
            _server = _container.GetConnectionString();
        }

        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<FraudDbContext>().Database.MigrateAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        if (_container is null)
        {
            await using var scope = Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<FraudDbContext>().Database.EnsureDeletedAsync();
        }

        await base.DisposeAsync();
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var connection = new NpgsqlConnectionStringBuilder(_server) { Database = _databaseName };
        builder.UseSetting("ConnectionStrings:Database", connection.ConnectionString);
        builder.UseSetting("Privacy:AccountHashKey", Convert.ToBase64String(new byte[32]));
        builder.UseSetting("RateLimit:PermitsPerSecond", "100000");
        builder.UseSetting("Webhook:Url", "https://receiver.test/alerts");
        builder.UseSetting("Webhook:Secret", WebhookReceiver.Secret);
        builder.UseSetting("Webhook:MaxAttempts", "3");
        AddClient(0, "payments", "scorer", "scorer-key");
        AddClient(1, "ayse", "analyst", "analyst-key");
        AddClient(2, "mehmet", "analyst", "analyst2-key");
        AddClient(3, "zeynep", "admin", "admin-key");

        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock));
            // Tests drive the dispatcher by hand, so its background loop stays off.
            services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
            services.AddHttpClient(Infrastructure.Notifications.OutboxDispatcher.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => Webhook);
        });

        void AddClient(int index, string name, string role, string key)
        {
            builder.UseSetting($"Auth:Clients:{index}:Name", name);
            builder.UseSetting($"Auth:Clients:{index}:Role", role);
            builder.UseSetting($"Auth:Clients:{index}:KeySha256",
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
        }
    }

    public async Task<T> WithDatabaseAsync<T>(Func<FraudDbContext, Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<FraudDbContext>());
    }

    private HttpClient ClientFor(string key)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", key);
        return client;
    }
}

/// <summary>Stands in for the system that receives alerts.</summary>
public sealed class WebhookReceiver : HttpMessageHandler
{
    public const string Secret = "only-used-by-tests-0123456789abcdef";

    public List<(Dictionary<string, string> Headers, string Body)> Received { get; } = [];
    public System.Net.HttpStatusCode Answer { get; set; } = System.Net.HttpStatusCode.OK;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Received.Add((
            request.Headers.ToDictionary(h => h.Key, h => h.Value.Single()),
            await request.Content!.ReadAsStringAsync(cancellationToken)));
        return new HttpResponseMessage(Answer);
    }
}

internal static class Requests
{
    public const string Iban = "TR330006100519786457841326"; // example from the IBAN registry

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    public static JsonObject Purchase(string customer, DateTimeOffset at, decimal amount = 100) => new()
    {
        ["transactionId"] = NewId("T"),
        ["customerId"] = customer,
        ["type"] = "CardPurchase",
        ["channel"] = "Pos",
        ["amount"] = amount,
        ["currency"] = "TRY",
        ["occurredAt"] = at,
    };

    public static JsonObject With(this JsonObject request, string name, JsonNode? value)
    {
        request[name] = value;
        return request;
    }

    public static async Task<JsonElement> ScoreAsync(this HttpClient client, JsonObject request)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/transactions/score", request, Ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    public static string Text(this JsonElement e, string name) => e.GetProperty(name).ToString();

    public static IEnumerable<string> Codes(this JsonElement e) =>
        e.GetProperty("signals").EnumerateArray().Select(s => s.Text("code"));

    /// <summary>Scores a transaction from a blocked device, the shortest way to an alert.</summary>
    public static async Task<JsonElement> ScoreFraudAsync(this ServiceFixture service, string? customer = null)
    {
        var device = NewId("dev");
        using var blocked = await service.Admin.PostAsJsonAsync("/api/v1/blocklist",
            new { kind = "Device", value = device, reason = "Seen in earlier fraud" }, Ct);
        blocked.EnsureSuccessStatusCode();
        return await service.Scorer.ScoreAsync(
            Purchase(customer ?? NewId("C"), service.Clock.GetUtcNow()).With("deviceId", device));
    }
}
