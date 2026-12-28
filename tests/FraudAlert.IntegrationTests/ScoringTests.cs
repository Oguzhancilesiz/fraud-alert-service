using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FraudAlert.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static FraudAlert.IntegrationTests.Requests;

namespace FraudAlert.IntegrationTests;

public class ScoringTests(ServiceFixture service)
{
    private DateTimeOffset Now => service.Clock.GetUtcNow();

    [Fact]
    public async Task An_ordinary_purchase_is_approved_without_an_alert()
    {
        var result = await service.Scorer.ScoreAsync(Purchase(NewId("C"), Now));

        Assert.Equal("Approve", result.Text("decision"));
        Assert.Equal("0", result.Text("score"));
        Assert.Equal("", result.Text("alertId"));
    }

    [Fact]
    public async Task A_retry_returns_the_first_answer_and_scores_nothing_twice()
    {
        var request = Purchase(NewId("C"), Now);
        using var first = await service.Scorer.PostAsJsonAsync("/api/v1/transactions/score", request, Ct);
        // The same moment and the same amount, spelled differently.
        request["occurredAt"] = Now.ToOffset(TimeSpan.FromHours(3));
        request["amount"] = 100.00m;
        using var second = await service.Scorer.PostAsJsonAsync("/api/v1/transactions/score", request, Ct);

        Assert.Equal("false", first.Headers.GetValues("X-Idempotent-Replay").Single());
        Assert.Equal("true", second.Headers.GetValues("X-Idempotent-Replay").Single());
        Assert.Equal(await first.Content.ReadAsStringAsync(Ct), await second.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Reusing_an_id_for_something_else_is_a_conflict()
    {
        var request = Purchase(NewId("C"), Now);
        await service.Scorer.ScoreAsync(request);
        using var response = await service.Scorer.PostAsJsonAsync(
            "/api/v1/transactions/score", request.With("amount", 999), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task The_same_request_sent_many_times_at_once_is_stored_once()
    {
        var request = Purchase(NewId("C"), Now);
        var body = request.ToJsonString();
        var results = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => service.Scorer.ScoreAsync(JsonNode.Parse(body)!.AsObject())));

        Assert.Single(results.Select(r => r.Text("scoredAt")).Distinct());
        var id = (string)request["transactionId"]!;
        Assert.Equal(1, await service.WithDatabaseAsync(db => db.Transactions.CountAsync(t => t.ExternalId == id, Ct)));
    }

    [Fact]
    public async Task One_id_sent_for_different_customers_at_once_is_accepted_once()
    {
        var id = NewId("T");
        var statuses = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var response = await service.Scorer.PostAsJsonAsync(
                "/api/v1/transactions/score", Purchase(NewId("C"), Now).With("transactionId", id), Ct);
            return response.StatusCode;
        }));

        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(7, statuses.Count(s => s == HttpStatusCode.Conflict));
    }

    /// <summary>
    /// Without the per-customer lock all of these would read an empty history and all would be approved.
    /// </summary>
    [Fact]
    public async Task Parallel_payments_cannot_slip_under_the_velocity_limit()
    {
        var customer = NewId("C");
        var results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => service.Scorer.ScoreAsync(Purchase(customer, Now))));

        Assert.Equal(5, results.Count(r => r.Text("decision") == "Approve"));
        Assert.Equal(7, results.Count(r => r.Codes().Contains("VELOCITY")));
    }

    [Fact]
    public async Task Impossible_travel_is_flagged()
    {
        var customer = NewId("C");
        var istanbul = new JsonObject { ["latitude"] = 41.01, ["longitude"] = 28.98 };
        var london = new JsonObject { ["latitude"] = 51.51, ["longitude"] = -0.13 };
        await service.Scorer.ScoreAsync(Purchase(customer, Now.AddMinutes(-30)).With("location", istanbul));

        var first = await service.Scorer.ScoreAsync(Purchase(customer, Now).With("location", london));
        var second = await service.Scorer.ScoreAsync(Purchase(customer, Now).With("location", london.DeepClone()));

        Assert.Contains("IMPOSSIBLE_TRAVEL", first.Codes());
        Assert.Contains("IMPOSSIBLE_TRAVEL", second.Codes()); // the flagged one did not become the new normal
    }

    [Fact]
    public async Task Many_customers_paying_one_account_is_flagged()
    {
        const string account = "DE89370400440532013000";
        var decisions = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var result = await service.Scorer.ScoreAsync(Purchase(NewId("C"), Now)
                .With("type", "Transfer").With("channel", "MobileApp").With("beneficiaryIban", account));
            decisions.Add(result.Text("decision"));
        }

        Assert.Equal(["Approve", "Approve", "Approve", "Approve", "Review"], decisions);
    }

    [Fact]
    public async Task The_account_number_is_never_stored()
    {
        var request = Purchase(NewId("C"), Now).With("type", "Transfer").With("beneficiaryIban", Iban);
        await service.Scorer.ScoreAsync(request);

        var id = (string)request["transactionId"]!;
        var row = await service.WithDatabaseAsync(db => db.Database
            .SqlQuery<string>($"select to_jsonb(t)::text as \"Value\" from transactions t where external_id = {id}")
            .SingleAsync(Ct));

        Assert.DoesNotContain(Iban, row, StringComparison.Ordinal);
        Assert.Contains("TR** **** 1326", row, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("amount", 0)]
    [InlineData("amount", 10.123)]
    [InlineData("currency", "USD")]
    [InlineData("type", "Gift")]
    [InlineData("type", 1)]
    [InlineData("customerId", "has spaces")]
    [InlineData("customerId", null)]
    [InlineData("merchantCategoryCode", "abc")]
    [InlineData("beneficiaryIban", "TR000000000000000000000000")]
    [InlineData("occurredAt", "2026-03-10T11:06:00Z")] // six minutes ahead of the clock
    public async Task Bad_input_is_rejected(string field, object? value)
    {
        using var response = await service.Scorer.PostAsJsonAsync("/api/v1/transactions/score",
            Purchase(NewId("C"), Now).With(field, JsonValue.Create(value)), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("latitude", 91)]
    [InlineData("longitude", -181)]
    public async Task Impossible_coordinates_are_rejected(string field, int value)
    {
        var location = new JsonObject { ["latitude"] = 41, ["longitude"] = 29 };
        location[field] = value;
        using var response = await service.Scorer.PostAsJsonAsync("/api/v1/transactions/score",
            Purchase(NewId("C"), Now).With("location", location), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_transfer_needs_a_beneficiary()
    {
        using var response = await service.Scorer.PostAsJsonAsync("/api/v1/transactions/score",
            Purchase(NewId("C"), Now).With("type", "Transfer"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
