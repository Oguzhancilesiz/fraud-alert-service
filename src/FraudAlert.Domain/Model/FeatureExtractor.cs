using FraudAlert.Domain.Transactions;

namespace FraudAlert.Domain.Model;

/// <summary>
/// Turns a transaction and its history into numbers. Training and serving call this same code, so the model never sees
/// a feature computed in two different ways.
/// </summary>
public static class FeatureExtractor
{
    public static readonly IReadOnlyList<string> Names =
    [
        "amount_log",
        "amount_vs_average_log",
        "new_device",
        "new_beneficiary",
        "hour_rarity",
        "count_10m",
        "count_24h",
        "travel_speed_log",
        "other_senders",
        "small_card_purchases_1h",
        "high_risk_merchant",
    ];

    private static readonly HashSet<string> HighRiskCategories = ["7995", "6051", "4829"];

    public static double[] Extract(Transaction transaction, CustomerHistory history)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(history);

        var amount = (double)transaction.Amount;
        var hasHistory = history.TrustedCount > 0;

        return
        [
            Math.Log(1 + amount),
            hasHistory ? Math.Log((1 + amount) / (1 + history.TrustedMeanAmount)) : 0,
            Flag(hasHistory && transaction.DeviceId is not null && !history.IsKnownDevice),
            Flag(hasHistory && transaction.BeneficiaryHash is not null && !history.IsKnownBeneficiary),
            hasHistory ? 1 - history.LocalHourShare : 0.5,
            history.RecentWithin(transaction, TimeSpan.FromMinutes(10)).Count(),
            history.Recent.Count,
            Math.Log(1 + (history.TravelTo(transaction)?.SpeedKmh ?? 0)),
            history.OtherSendersToBeneficiary,
            history.RecentWithin(transaction, TimeSpan.FromHours(1))
                .Count(t => t.Type == TransactionType.CardPurchase && t.Amount <= 20),
            Flag(transaction.MerchantCategoryCode is { } mcc && HighRiskCategories.Contains(mcc)),
        ];
    }

    private static double Flag(bool value) => value ? 1 : 0;
}
