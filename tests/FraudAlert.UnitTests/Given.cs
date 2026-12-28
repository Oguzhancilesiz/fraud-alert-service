using FraudAlert.Domain.Transactions;

namespace FraudAlert.UnitTests;

/// <summary>An ordinary Tuesday afternoon purchase by an ordinary customer; each test changes only what it is about.</summary>
internal static class Given
{
    public static readonly DateTimeOffset Now = new(2026, 3, 10, 14, 0, 0, TimeSpan.FromHours(3));
    public static readonly GeoPoint Istanbul = new(41.01, 28.98);
    public static readonly GeoPoint Ankara = new(39.93, 32.86);
    public static readonly GeoPoint London = new(51.51, -0.13);

    public static readonly Transaction Purchase = new()
    {
        Id = "T-1",
        CustomerId = "C-1",
        Type = TransactionType.CardPurchase,
        Channel = Channel.Pos,
        Amount = 250,
        OccurredAt = Now,
    };

    public static readonly Transaction Transfer = Purchase with
    {
        Type = TransactionType.Transfer,
        Channel = Channel.MobileApp,
        DeviceId = "phone",
        BeneficiaryHash = "account",
    };

    /// <summary>100 trusted transactions, 200 on average, spread over the afternoon.</summary>
    public static readonly CustomerHistory History = new()
    {
        TrustedCount = 100,
        TrustedMeanAmount = 200,
        TrustedStdDevAmount = 50,
        TrustedCountByHour = [.. Enumerable.Range(0, 24).Select(h => h is >= 10 and < 20 ? 10 : 0)],
        LocalHour = 14,
        IsKnownDevice = true,
        IsKnownBeneficiary = true,
        Recent = [],
        OtherSendersToBeneficiary = 0,
        IsDeviceBlocked = false,
        IsBeneficiaryBlocked = false,
    };

    public static IReadOnlyList<Transaction> Earlier(Transaction like, params double[] minutesAgo) =>
        [.. minutesAgo.Select(m => like with { Id = $"past-{m}", OccurredAt = Now.AddMinutes(-m) })];
}
