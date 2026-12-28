using System.Globalization;
using FraudAlert.Domain.Transactions;

namespace FraudAlert.Domain.Rules;

public sealed class BlocklistRule(BlocklistSettings s)
    : FraudRule<BlocklistSettings>("BLOCKLIST", "Device or beneficiary account is on the blocklist.", s)
{
    public override string? Check(Transaction transaction, CustomerHistory history) =>
        (history.IsDeviceBlocked, history.IsBeneficiaryBlocked) switch
        {
            (true, true) => "The device and the beneficiary account are both on the blocklist.",
            (true, false) => "The device is on the blocklist.",
            (false, true) => "The beneficiary account is on the blocklist.",
            _ => null,
        };
}

public sealed class AmountAnomalyRule(AmountAnomalySettings s)
    : FraudRule<AmountAnomalySettings>("AMOUNT_ANOMALY", "Amount is far above what this customer normally spends.", s)
{
    public override string? Check(Transaction transaction, CustomerHistory history)
    {
        if (history.TrustedCount < Settings.MinHistory || transaction.Amount < Settings.MinAmount)
        {
            return null;
        }

        var amount = (double)transaction.Amount;
        var limit = Math.Max(
            history.TrustedMeanAmount + Settings.MinStandardDeviations * history.TrustedStdDevAmount,
            history.TrustedMeanAmount * Settings.MinTimesMean);

        return amount > limit
            ? string.Create(CultureInfo.InvariantCulture,
                $"Amount is {amount / history.TrustedMeanAmount:0.#}x the customer's 90-day average.")
            : null;
    }
}

public sealed class VelocityRule(VelocitySettings s)
    : FraudRule<VelocitySettings>("VELOCITY", "Too many transactions in a short time.", s)
{
    public override string? Check(Transaction transaction, CustomerHistory history)
    {
        var count = history.RecentWithin(transaction, Settings.Window).Count() + 1;
        return count > Settings.MaxCount
            ? string.Create(CultureInfo.InvariantCulture,
                $"{count} transactions within {Settings.Window.TotalMinutes:0} minutes.")
            : null;
    }
}

public sealed class ImpossibleTravelRule(ImpossibleTravelSettings s)
    : FraudRule<ImpossibleTravelSettings>("IMPOSSIBLE_TRAVEL", "Two places too far apart for the time between them.", s)
{
    public override string? Check(Transaction transaction, CustomerHistory history) =>
        history.TravelTo(transaction) is { } travel
        && travel.DistanceKm >= Settings.MinDistanceKm
        && travel.SpeedKmh > Settings.MaxSpeedKmh
            ? string.Create(CultureInfo.InvariantCulture,
                $"{travel.DistanceKm:0} km from the previous transaction, which would need {travel.SpeedKmh:0} km/h.")
            : null;
}

public sealed class NewDeviceRule(NewDeviceSettings s)
    : FraudRule<NewDeviceSettings>("NEW_DEVICE", "Established customer, first use of this device, notable amount.", s)
{
    public override string? Check(Transaction transaction, CustomerHistory history) =>
        transaction.DeviceId is not null
        && !history.IsKnownDevice
        && history.TrustedCount >= Settings.MinHistory
        && transaction.Amount >= Settings.MinAmount
            ? "First transaction from this device."
            : null;
}

public sealed class NewBeneficiaryRule(NewBeneficiarySettings s)
    : FraudRule<NewBeneficiarySettings>("NEW_BENEFICIARY", "Large transfer to an account this customer never paid.", s)
{
    public override string? Check(Transaction transaction, CustomerHistory history) =>
        transaction.BeneficiaryHash is not null
        && !history.IsKnownBeneficiary
        && transaction.Amount >= Settings.MinAmount
            ? "First transfer to this beneficiary, and the amount is large."
            : null;
}

public sealed class UnusualHourRule(UnusualHourSettings s)
    : FraudRule<UnusualHourSettings>("UNUSUAL_HOUR", "Customer is almost never active at this hour.", s)
{
    public override string? Check(Transaction transaction, CustomerHistory history) =>
        history.TrustedCount >= Settings.MinHistory
        && transaction.Amount >= Settings.MinAmount
        && history.LocalHourShare < Settings.MaxHourShare
            ? string.Create(CultureInfo.InvariantCulture,
                $"Customer is rarely active around {history.LocalHour:00}:00 ({history.LocalHourShare:0.0%} of past activity).")
            : null;
}

public sealed class StructuringRule(StructuringSettings s)
    : FraudRule<StructuringSettings>("STRUCTURING", "Repeated transfers kept just under a limit within 24 hours.", s)
{
    public override string? Check(Transaction transaction, CustomerHistory history)
    {
        if (!IsJustUnderLimit(transaction))
        {
            return null;
        }

        var count = history.Recent.Count(IsJustUnderLimit) + 1;
        return count >= Settings.MinCount
            ? $"{count} transfers just under the limit within 24 hours."
            : null;
    }

    private bool IsJustUnderLimit(Transaction t) =>
        t.Type == TransactionType.Transfer
        && t.Amount < Settings.Limit
        && t.Amount >= Settings.Limit * (decimal)Settings.NearLimitRatio;
}

public sealed class CardTestingRule(CardTestingSettings s)
    : FraudRule<CardTestingSettings>("CARD_TESTING", "Several tiny card purchases followed by a large one.", s)
{
    public override string? Check(Transaction transaction, CustomerHistory history)
    {
        if (transaction.Type != TransactionType.CardPurchase || transaction.Amount < Settings.MinAmount)
        {
            return null;
        }

        var small = history.RecentWithin(transaction, Settings.Window)
            .Count(t => t.Type == TransactionType.CardPurchase && t.Amount <= Settings.SmallAmount);
        return small >= Settings.MinSmallPurchases
            ? string.Create(CultureInfo.InvariantCulture,
                $"{small} very small card purchases in the last {Settings.Window.TotalMinutes:0} minutes, then a large one.")
            : null;
    }
}

public sealed class BeneficiaryFanInRule(BeneficiaryFanInSettings s)
    : FraudRule<BeneficiaryFanInSettings>("BENEFICIARY_FAN_IN", "Many customers pay the same account in a day (possible mule account).", s)
{
    public override string? Check(Transaction transaction, CustomerHistory history)
    {
        var senders = history.OtherSendersToBeneficiary + 1;
        return transaction.BeneficiaryHash is not null && senders >= Settings.MinDistinctSenders
            ? $"{senders} different customers paid this account within 24 hours."
            : null;
    }
}

public sealed class HighRiskMerchantRule(HighRiskMerchantSettings s)
    : FraudRule<HighRiskMerchantSettings>("HIGH_RISK_MERCHANT", "Merchant category with a higher fraud rate.", s)
{
    private readonly HashSet<string> _codes =
        [.. s.CategoryCodes.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

    public override string? Check(Transaction transaction, CustomerHistory history) =>
        transaction.MerchantCategoryCode is { } mcc && _codes.Contains(mcc)
            ? $"Merchant category {mcc} is high risk."
            : null;
}

public static class RuleSet
{
    public static IReadOnlyList<IFraudRule> Create(RuleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return
        [
            new BlocklistRule(options.Blocklist),
            new AmountAnomalyRule(options.AmountAnomaly),
            new VelocityRule(options.Velocity),
            new ImpossibleTravelRule(options.ImpossibleTravel),
            new NewDeviceRule(options.NewDevice),
            new NewBeneficiaryRule(options.NewBeneficiary),
            new UnusualHourRule(options.UnusualHour),
            new StructuringRule(options.Structuring),
            new CardTestingRule(options.CardTesting),
            new BeneficiaryFanInRule(options.BeneficiaryFanIn),
            new HighRiskMerchantRule(options.HighRiskMerchant),
        ];
    }
}
