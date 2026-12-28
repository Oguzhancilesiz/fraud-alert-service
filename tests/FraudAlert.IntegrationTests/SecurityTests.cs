using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FraudAlert.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FraudAlert.IntegrationTests.Requests;

namespace FraudAlert.IntegrationTests;

public class SecurityTests(ServiceFixture service)
{
    [Theory]
    [InlineData("anonymous", 401, 401, 401)]
    [InlineData("scorer", 200, 403, 403)]
    [InlineData("analyst", 403, 200, 403)]
    [InlineData("admin", 403, 200, 200)]
    public async Task Each_role_can_do_its_own_job_only(string role, int score, int alerts, int blocklist)
    {
        var client = role switch
        {
            "scorer" => service.Scorer,
            "analyst" => service.Analyst,
            "admin" => service.Admin,
            _ => service.Anonymous,
        };

        using var a = await client.PostAsJsonAsync(
            "/api/v1/transactions/score", Purchase(NewId("C"), service.Clock.GetUtcNow()), Ct);
        using var b = await client.GetAsync("/api/v1/alerts", Ct);
        using var c = await client.GetAsync("/api/v1/blocklist", Ct);

        Assert.Equal((score, alerts, blocklist), ((int)a.StatusCode, (int)b.StatusCode, (int)c.StatusCode));
    }

    [Fact]
    public async Task An_unknown_key_is_refused()
    {
        using var client = service.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "wrong");
        using var response = await client.GetAsync("/api/v1/alerts", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_checks_need_no_key(string path)
    {
        using var response = await service.Anonymous.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Blocked_accounts_are_shown_masked_and_removal_leaves_a_trace()
    {
        var body = new { kind = "Beneficiary", value = "GB82WEST12345698765432", reason = "Mule account, case 42" };
        using var created = await service.Admin.PostAsJsonAsync("/api/v1/blocklist", body, Ct);
        using var again = await service.Admin.PostAsJsonAsync("/api/v1/blocklist", body, Ct);
        var entry = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("GB** **** 5432", entry.Text("value"));

        using var removed = await service.Admin.DeleteAsync($"/api/v1/blocklist/{entry.Text("id")}", Ct);
        using var removedAgain = await service.Admin.DeleteAsync($"/api/v1/blocklist/{entry.Text("id")}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, removedAgain.StatusCode);

        var id = Guid.Parse(entry.Text("id"));
        var stored = await service.WithDatabaseAsync(
            db => db.Blocklist.IgnoreQueryFilters().SingleAsync(b => b.Id == id, Ct));
        Assert.Equal("zeynep", stored.RemovedBy);
    }
}
