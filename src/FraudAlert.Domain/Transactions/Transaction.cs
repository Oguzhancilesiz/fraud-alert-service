namespace FraudAlert.Domain.Transactions;

public enum TransactionType
{
    CardPurchase,
    Transfer,
    CashWithdrawal,
}

public enum Channel
{
    Pos,
    ECommerce,
    MobileApp,
    InternetBanking,
    Atm,
    Branch,
}

/// <summary>
/// The transaction as the rules see it. It holds no raw account number: the beneficiary is a keyed hash,
/// which is enough to answer "have we seen this account before?".
/// </summary>
public sealed record Transaction
{
    public required string Id { get; init; }
    public required string CustomerId { get; init; }
    public required TransactionType Type { get; init; }
    public required Channel Channel { get; init; }
    public required decimal Amount { get; init; }
    public required DateTimeOffset OccurredAt { get; init; }
    public string? DeviceId { get; init; }
    public string? BeneficiaryHash { get; init; }
    public string? MerchantCategoryCode { get; init; }
    public GeoPoint? Location { get; init; }
}
