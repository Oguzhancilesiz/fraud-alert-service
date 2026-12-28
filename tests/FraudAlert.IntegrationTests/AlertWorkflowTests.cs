using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static FraudAlert.IntegrationTests.Requests;

namespace FraudAlert.IntegrationTests;

public class AlertWorkflowTests(ServiceFixture service)
{
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private Task<JsonElement> GetAsync(string alertId) =>
        service.Analyst.GetFromJsonAsync<JsonElement>($"/api/v1/alerts/{alertId}", Ct);

    private static Task<HttpResponseMessage> AssignAsync(HttpClient client, JsonElement alert) =>
        client.PostAsJsonAsync($"/api/v1/alerts/{alert.Text("id")}/assign",
            new { version = alert.GetProperty("version").GetUInt32() }, Ct);

    private static Task<HttpResponseMessage> CloseAsync(HttpClient client, JsonElement alert, string outcome) =>
        client.PostAsJsonAsync($"/api/v1/alerts/{alert.Text("id")}/close",
            new { version = alert.GetProperty("version").GetUInt32(), outcome, note = "Called the customer." }, Ct);

    [Fact]
    public async Task From_alert_to_verdict()
    {
        var scored = await service.ScoreFraudAsync();
        Assert.Equal("Decline", scored.Text("decision"));

        var alert = await GetAsync(scored.Text("alertId"));
        Assert.Equal("Open", alert.Text("status"));
        Assert.Equal("Critical", alert.Text("severity"));

        alert = await ReadAsync(await AssignAsync(service.Analyst, alert));
        Assert.Equal("InReview", alert.Text("status"));
        Assert.Equal("ayse", alert.Text("assignedTo"));

        alert = await ReadAsync(await CloseAsync(service.Analyst, alert, "ConfirmedFraud"));
        Assert.Equal("Closed", alert.Text("status"));
        Assert.Equal(["Created", "Assigned", "Closed"],
            alert.GetProperty("history").EnumerateArray().Select(e => e.Text("type")));
    }

    [Fact]
    public async Task Two_analysts_cannot_both_take_an_alert()
    {
        var alert = await GetAsync((await service.ScoreFraudAsync()).Text("alertId"));
        var answers = await Task.WhenAll(AssignAsync(service.Analyst, alert), AssignAsync(service.OtherAnalyst, alert));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.StatusCode).Order());
    }

    [Fact]
    public async Task Closing_someone_elses_alert_is_refused()
    {
        var alert = await GetAsync((await service.ScoreFraudAsync()).Text("alertId"));
        alert = await ReadAsync(await AssignAsync(service.Analyst, alert));

        using var response = await CloseAsync(service.OtherAnalyst, alert, "FalsePositive");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData("FalsePositive", true)]
    [InlineData("ConfirmedFraud", false)]
    public async Task The_verdict_decides_whether_the_transaction_joins_the_profile(string outcome, bool trusted)
    {
        var scored = await service.ScoreFraudAsync();
        var alert = await ReadAsync(await AssignAsync(service.Analyst, await GetAsync(scored.Text("alertId"))));
        await ReadAsync(await CloseAsync(service.Analyst, alert, outcome));

        var id = scored.Text("transactionId");
        Assert.Equal(trusted, await service.WithDatabaseAsync(
            db => db.Transactions.Where(t => t.ExternalId == id).Select(t => t.IsTrusted).SingleAsync(Ct)));
    }

    [Theory]
    [InlineData("update alert_events set actor = 'nobody'")]
    [InlineData("delete from alert_events")]
    [InlineData("truncate alert_events")]
    public async Task The_audit_trail_cannot_be_rewritten(string sql)
    {
        await service.ScoreFraudAsync();
#pragma warning disable EF1002 // constant text from the attributes above
        var error = await Assert.ThrowsAsync<PostgresException>(
            () => service.WithDatabaseAsync(db => db.Database.ExecuteSqlRawAsync(sql, Ct)));
#pragma warning restore EF1002
        Assert.Contains("append-only", error.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Paging_visits_every_alert_once()
    {
        for (var i = 0; i < 5; i++)
        {
            await service.ScoreFraudAsync();
        }

        var seen = new List<string>();
        string? before = null;
        do
        {
            var page = await service.Analyst.GetFromJsonAsync<JsonElement>(
                $"/api/v1/alerts?limit=2{(before is null ? "" : $"&before={before}")}", Ct);
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(a => a.Text("id")));
            before = page.GetProperty("next").GetString();
        }
        while (before is not null);

        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.Equal(await service.WithDatabaseAsync(db => db.Alerts.CountAsync(Ct)), seen.Count);
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=101")]
    [InlineData("status=Lost")]
    public async Task Bad_filters_are_rejected(string query)
    {
        using var response = await service.Analyst.GetAsync($"/api/v1/alerts?{query}", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Rule_performance_reflects_the_verdicts()
    {
        var alert = await GetAsync((await service.ScoreFraudAsync()).Text("alertId"));
        alert = await ReadAsync(await AssignAsync(service.Analyst, alert));
        await ReadAsync(await CloseAsync(service.Analyst, alert, "ConfirmedFraud"));

        var rules = await service.Analyst.GetFromJsonAsync<JsonElement>("/api/v1/rules/performance", Ct);
        var blocklist = rules.EnumerateArray().Single(r => r.Text("code") == "BLOCKLIST");

        Assert.True(blocklist.GetProperty("confirmedFraud").GetInt32() >= 1);
        Assert.InRange(blocklist.GetProperty("precision").GetDouble(), 0.01, 1);
    }
}
