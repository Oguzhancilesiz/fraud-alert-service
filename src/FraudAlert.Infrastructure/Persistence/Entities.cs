using FraudAlert.Domain.Rules;
using FraudAlert.Domain.Scoring;
using FraudAlert.Domain.Transactions;

namespace FraudAlert.Infrastructure.Persistence;

/// <summary>A scored transaction, kept with the exact reasons and model version behind its decision.</summary>
public sealed class ScoredTransaction
{
    public Guid Id { get; init; }

    /// <summary>The caller's id. Unique, which is what makes scoring safe to retry.</summary>
    public required string ExternalId { get; init; }

    /// <summary>Tells a harmless retry apart from a reused id with different content.</summary>
    public required string RequestHash { get; init; }

    public required string CustomerId { get; init; }
    public required TransactionType Type { get; init; }
    public required Channel Channel { get; init; }
    public required decimal Amount { get; init; }
    public required DateTimeOffset OccurredAt { get; init; }
    public string? DeviceId { get; init; }
    public string? BeneficiaryHash { get; init; }
    public string? BeneficiaryMasked { get; init; }
    public string? MerchantCategoryCode { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public required DateTimeOffset ScoredAt { get; init; }

    public required int Score { get; init; }
    public required Decision Decision { get; init; }
    public required IReadOnlyList<Signal> Signals { get; init; }
    public double? ModelProbability { get; init; }
    public string? ModelVersion { get; init; }

    /// <summary>See <see cref="PastTransaction"/>.</summary>
    public bool IsTrusted { get; set; }

    public Transaction ToDomain() => new()
    {
        Id = ExternalId,
        CustomerId = CustomerId,
        Type = Type,
        Channel = Channel,
        Amount = Amount,
        OccurredAt = OccurredAt,
        DeviceId = DeviceId,
        BeneficiaryHash = BeneficiaryHash,
        MerchantCategoryCode = MerchantCategoryCode,
        Location = Latitude is { } lat && Longitude is { } lon ? new GeoPoint(lat, lon) : null,
    };
}

public enum BlocklistKind
{
    Device,
    Beneficiary,
}

public sealed class BlocklistEntry
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required BlocklistKind Kind { get; init; }

    /// <summary>Device id, or the keyed hash of the account.</summary>
    public required string Value { get; init; }

    /// <summary>What people see: the device id, or the masked account.</summary>
    public required string DisplayValue { get; init; }

    public required string Reason { get; init; }
    public required string CreatedBy { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Removed entries stay in the table, so "who unblocked this, and when?" always has an answer.</summary>
    public string? RemovedBy { get; init; }

    public DateTimeOffset? RemovedAt { get; init; }
}

/// <summary>A notification waiting to be delivered, written in the same transaction as the alert it reports.</summary>
public sealed class OutboxMessage
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Type { get; init; }
    public required string Payload { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset? AbandonedAt { get; set; }
    public string? LastError { get; set; }
}
