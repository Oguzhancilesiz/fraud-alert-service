using System.Text.Json;
using System.Text.Json.Serialization;
using FraudAlert.Domain.Alerts;
using FraudAlert.Infrastructure.Persistence;

namespace FraudAlert.Infrastructure.Notifications;

/// <summary>What a receiver learns about an alert. No customer, account or device leaves the service here.</summary>
internal sealed record AlertNotification(
    Guid AlertId,
    string TransactionId,
    AlertSeverity Severity,
    int Score,
    string Decision,
    IReadOnlyList<string> Signals,
    DateTimeOffset CreatedAt)
{
    public const string EventType = "alert.created";

    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static OutboxMessage Create(Alert alert, ScoredTransaction transaction)
    {
        var body = new AlertNotification(
            alert.Id,
            transaction.ExternalId,
            alert.Severity,
            transaction.Score,
            transaction.Decision.ToString(),
            [.. transaction.Signals.Select(s => s.Code)],
            alert.CreatedAt);

        return new OutboxMessage
        {
            Type = EventType,
            Payload = JsonSerializer.Serialize(body, Json),
            CreatedAt = alert.CreatedAt,
            NextAttemptAt = alert.CreatedAt,
        };
    }
}
