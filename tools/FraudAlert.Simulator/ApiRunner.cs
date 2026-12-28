using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FraudAlert.Domain.Scoring;

namespace FraudAlert.Simulator;

/// <summary>Sends the stream to a running service and lets a simulated analyst close every alert.</summary>
public sealed class ApiRunner(Uri baseAddress, string scorerKey, string analystKey)
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private sealed record Scored(Decision Decision, Guid? AlertId);

    private sealed record AlertState(uint Version, string Status);

    public async Task<(Report Report, IReadOnlyList<double> LatenciesMs)> RunAsync(IReadOnlyList<SyntheticEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);

        using var scorer = NewClient(scorerKey);
        using var analyst = NewClient(analystKey);
        var report = new Report();
        var latencies = new List<double>(events.Count);

        foreach (var e in events)
        {
            var started = Stopwatch.GetTimestamp();
            using var response = await scorer.PostAsJsonAsync("api/v1/transactions/score", ToRequest(e), Json);
            latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            response.EnsureSuccessStatusCode();

            var scored = (await response.Content.ReadFromJsonAsync<Scored>(Json))!;
            report.Add(e, scored.Decision);
            if (scored.AlertId is { } alertId)
            {
                await CloseAsync(analyst, alertId, e.IsFraud);
            }
        }

        return (report, latencies);
    }

    private static async Task CloseAsync(HttpClient analyst, Guid alertId, bool isFraud)
    {
        var alert = (await analyst.GetFromJsonAsync<AlertState>($"api/v1/alerts/{alertId}", Json))!;
        if (alert.Status == "Closed")
        {
            return; // The simulation was run twice with the same data.
        }

        using var assigned = await analyst.PostAsJsonAsync($"api/v1/alerts/{alertId}/assign", new { alert.Version }, Json);
        assigned.EnsureSuccessStatusCode();
        alert = (await assigned.Content.ReadFromJsonAsync<AlertState>(Json))!;

        using var closed = await analyst.PostAsJsonAsync($"api/v1/alerts/{alertId}/close", new
        {
            alert.Version,
            Outcome = isFraud ? "ConfirmedFraud" : "FalsePositive",
            Note = "Closed by the simulator, which knows the truth.",
        }, Json);
        closed.EnsureSuccessStatusCode();
    }

    private static object ToRequest(SyntheticEvent e) => new
    {
        TransactionId = e.Transaction.Id,
        e.Transaction.CustomerId,
        e.Transaction.Type,
        e.Transaction.Channel,
        e.Transaction.Amount,
        Currency = "TRY",
        e.Transaction.OccurredAt,
        e.Transaction.DeviceId,
        BeneficiaryIban = e.Iban,
        e.Transaction.MerchantCategoryCode,
        e.Transaction.Location,
    };

    private HttpClient NewClient(string key)
    {
        var client = new HttpClient { BaseAddress = baseAddress };
        client.DefaultRequestHeaders.Add("X-Api-Key", key);
        return client;
    }
}
