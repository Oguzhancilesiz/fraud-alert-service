using FraudAlert.Domain.Rules;
using FraudAlert.Domain.Scoring;

namespace FraudAlert.Domain.Alerts;

public enum AlertSeverity
{
    Medium,
    High,
    Critical,
}

public enum AlertStatus
{
    Open,
    InReview,
    Closed,
}

public enum AlertOutcome
{
    ConfirmedFraud,
    FalsePositive,
}

public enum AlertEventType
{
    Created,
    Assigned,
    Closed,
}

/// <summary>One line of the audit trail. Rows are only ever added; the database rejects updates and deletes.</summary>
public sealed class AlertEvent
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid AlertId { get; init; }
    public AlertEventType Type { get; init; }
    public required string Actor { get; init; }
    public string? Note { get; init; }
    public DateTimeOffset At { get; init; }
}

/// <summary>A rule of the alert workflow was broken, e.g. closing an alert that belongs to someone else.</summary>
public sealed class AlertWorkflowException(string message) : Exception(message);

/// <summary>Open → InReview → Closed. Every step is written to the audit trail with the person who did it.</summary>
public sealed class Alert
{
    public const string SystemActor = "system";

    private readonly List<AlertEvent> _events = [];

    private Alert()
    {
    }

    public Guid Id { get; private init; }
    public Guid TransactionId { get; private init; }
    public AlertSeverity Severity { get; private init; }
    public AlertStatus Status { get; private set; }
    public AlertOutcome? Outcome { get; private set; }
    public string? AssignedTo { get; private set; }
    public DateTimeOffset CreatedAt { get; private init; }
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Optimistic concurrency token, maintained by the database.</summary>
    public uint Version { get; private set; }

    public IReadOnlyList<AlertEvent> Events => _events;

    public static Alert Raise(Guid transactionId, RiskAssessment assessment, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(assessment);
        if (assessment.Decision == Decision.Approve)
        {
            throw new ArgumentException("An approved transaction has no alert.", nameof(assessment));
        }

        var alert = new Alert
        {
            Id = Guid.CreateVersion7(now),
            TransactionId = transactionId,
            Severity = SeverityOf(assessment),
            Status = AlertStatus.Open,
            CreatedAt = now,
        };
        alert.Record(AlertEventType.Created, SystemActor, null, now);
        return alert;
    }

    public void AssignTo(string analyst, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(analyst);
        EnsureNotClosed();
        if (AssignedTo == analyst)
        {
            return;
        }

        AssignedTo = analyst;
        Status = AlertStatus.InReview;
        Record(AlertEventType.Assigned, analyst, null, now);
    }

    public void Close(string analyst, AlertOutcome outcome, string note, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        EnsureNotClosed();
        if (AssignedTo != analyst)
        {
            throw new AlertWorkflowException("Only the analyst the alert is assigned to can close it.");
        }

        Status = AlertStatus.Closed;
        Outcome = outcome;
        ClosedAt = now;
        Record(AlertEventType.Closed, analyst, $"{outcome}: {note}", now);
    }

    private void EnsureNotClosed()
    {
        if (Status == AlertStatus.Closed)
        {
            throw new AlertWorkflowException("The alert is already closed.");
        }
    }

    private void Record(AlertEventType type, string actor, string? note, DateTimeOffset now) =>
        _events.Add(new AlertEvent { AlertId = Id, Type = type, Actor = actor, Note = note, At = now });

    private static AlertSeverity SeverityOf(RiskAssessment assessment) =>
        assessment.Signals.Any(s => s.Code == "BLOCKLIST") ? AlertSeverity.Critical
        : assessment.Decision == Decision.Decline ? AlertSeverity.High
        : AlertSeverity.Medium;
}
