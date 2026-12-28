using FraudAlert.Domain.Rules;
using FraudAlert.Domain.Transactions;

namespace FraudAlert.UnitTests;

public class RuleTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void Blocklist_fires_on_either_match(bool device, bool beneficiary, bool fires) =>
        Check(new BlocklistRule(new()), Given.Transfer,
            Given.History with { IsDeviceBlocked = device, IsBeneficiaryBlocked = beneficiary }, fires);

    [Theory]
    [InlineData(1_000, false)] // mean 200, deviation 50, so the limit is 3 x mean = 600, but 1,000 is the minimum amount
    [InlineData(999, false)]
    [InlineData(1_001, true)]
    public void Amount_anomaly_compares_with_the_customers_own_average(int amount, bool fires) =>
        Check(new AmountAnomalyRule(new() { MinAmount = 1_001 }), Given.Purchase with { Amount = amount }, Given.History, fires);

    [Fact]
    public void Amount_anomaly_respects_customers_whose_spending_varies_a_lot() =>
        // 4 deviations above the mean is 200 + 4 * 500 = 2,200.
        Check(new AmountAnomalyRule(new()), Given.Purchase with { Amount = 2_200 },
            Given.History with { TrustedStdDevAmount = 500 }, fires: false);

    [Fact]
    public void Amount_anomaly_stays_silent_without_enough_history() =>
        Check(new AmountAnomalyRule(new()), Given.Purchase with { Amount = 50_000 },
            Given.History with { TrustedCount = 9 }, fires: false);

    [Theory]
    [InlineData(4, false)] // the fifth transaction is still allowed
    [InlineData(5, true)]
    public void Velocity_counts_the_current_transaction(int earlier, bool fires) =>
        Check(new VelocityRule(new()), Given.Purchase, Given.History with
        {
            Recent = Given.Earlier(Given.Purchase, [.. Enumerable.Range(1, earlier).Select(i => (double)i)]),
        }, fires);

    [Fact]
    public void Velocity_ignores_what_is_outside_the_window() =>
        Check(new VelocityRule(new()), Given.Purchase,
            Given.History with { Recent = Given.Earlier(Given.Purchase, 1, 2, 3, 4, 11, 12) }, fires: false);

    [Theory]
    [InlineData(60, true)]   // 2,500 km in an hour
    [InlineData(240, false)] // a normal flight
    public void Impossible_travel_judges_speed_not_distance(int minutesAgo, bool fires) =>
        Check(new ImpossibleTravelRule(new()), Given.Purchase with { Location = Given.London },
            Given.History with { LastLocated = new(Given.Istanbul, Given.Now.AddMinutes(-minutesAgo)) }, fires);

    [Fact]
    public void Impossible_travel_ignores_short_distances_with_unsynchronised_clocks() =>
        Check(new ImpossibleTravelRule(new()), Given.Purchase with { Location = new(41.2, 29.2) },
            Given.History with { LastLocated = new(Given.Istanbul, Given.Now) }, fires: false);

    [Fact]
    public void Impossible_travel_handles_two_places_at_the_same_instant() =>
        Check(new ImpossibleTravelRule(new()), Given.Purchase with { Location = Given.Ankara },
            Given.History with { LastLocated = new(Given.Istanbul, Given.Now) }, fires: true);

    [Fact]
    public void Impossible_travel_needs_two_locations()
    {
        Check(new ImpossibleTravelRule(new()), Given.Purchase with { Location = Given.London }, Given.History, fires: false);
        Check(new ImpossibleTravelRule(new()), Given.Purchase,
            Given.History with { LastLocated = new(Given.London, Given.Now) }, fires: false);
    }

    [Theory]
    [InlineData(2_500, false, 100, true)]
    [InlineData(2_499, false, 100, false)] // small amount
    [InlineData(2_500, true, 100, false)]  // known device
    [InlineData(2_500, false, 4, false)]   // new customer: every device is new
    public void New_device(int amount, bool known, int trustedCount, bool fires) =>
        Check(new NewDeviceRule(new()), Given.Transfer with { Amount = amount },
            Given.History with { IsKnownDevice = known, TrustedCount = trustedCount }, fires);

    [Theory]
    [InlineData(10_000, false, true)]
    [InlineData(9_999, false, false)]
    [InlineData(10_000, true, false)]
    public void New_beneficiary(int amount, bool known, bool fires) =>
        Check(new NewBeneficiaryRule(new()), Given.Transfer with { Amount = amount },
            Given.History with { IsKnownBeneficiary = known }, fires);

    [Theory]
    [InlineData(3, true)]
    [InlineData(14, false)]
    [InlineData(9, false)]  // next to a busy hour
    [InlineData(20, false)]
    public void Unusual_hour(int localHour, bool fires) =>
        Check(new UnusualHourRule(new()), Given.Purchase with { Amount = 5_000 },
            Given.History with { LocalHour = localHour }, fires);

    [Fact]
    public void Unusual_hour_wraps_around_midnight()
    {
        var nightOwl = new int[24];
        nightOwl[23] = 100;
        Check(new UnusualHourRule(new()), Given.Purchase with { Amount = 5_000 },
            Given.History with { TrustedCountByHour = nightOwl, LocalHour = 0 }, fires: false);
    }

    [Theory]
    [InlineData(95_000, 2, true)]
    [InlineData(95_000, 1, false)]
    [InlineData(100_000, 2, false)] // at the limit is not under it
    [InlineData(79_999, 2, false)]
    public void Structuring(int amount, int earlierTransfers, bool fires) =>
        Check(new StructuringRule(new()), Given.Transfer with { Amount = amount }, Given.History with
        {
            Recent = Given.Earlier(Given.Transfer with { Amount = 90_000 },
                [.. Enumerable.Range(1, earlierTransfers).Select(i => i * 60.0)]),
        }, fires);

    [Theory]
    [InlineData(5_000, 3, true)]
    [InlineData(5_000, 2, false)]
    [InlineData(500, 3, false)]
    public void Card_testing(int amount, int tinyPurchases, bool fires) =>
        Check(new CardTestingRule(new()), Given.Purchase with { Amount = amount }, Given.History with
        {
            Recent = Given.Earlier(Given.Purchase with { Amount = 5 },
                [.. Enumerable.Range(1, tinyPurchases).Select(i => i * 5.0)]),
        }, fires);

    [Theory]
    [InlineData(4, true)] // four others plus this customer
    [InlineData(3, false)]
    public void Beneficiary_fan_in(int otherSenders, bool fires) =>
        Check(new BeneficiaryFanInRule(new()), Given.Transfer,
            Given.History with { OtherSendersToBeneficiary = otherSenders }, fires);

    [Theory]
    [InlineData("7995", true)]
    [InlineData("5411", false)]
    [InlineData(null, false)]
    public void High_risk_merchant(string? mcc, bool fires) =>
        Check(new HighRiskMerchantRule(new()), Given.Purchase with { MerchantCategoryCode = mcc }, Given.History, fires);

    [Fact]
    public void An_ordinary_transaction_triggers_nothing()
    {
        foreach (var rule in RuleSet.Create(new RuleOptions()))
        {
            Assert.Null(rule.Check(Given.Purchase, Given.History));
            Assert.Null(rule.Check(Given.Transfer, Given.History));
        }
    }

    [Fact]
    public void Rule_codes_are_unique()
    {
        var codes = RuleSet.Create(new RuleOptions()).Select(r => r.Code).ToList();
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    private static void Check(IFraudRule rule, Transaction transaction, CustomerHistory history, bool fires) =>
        Assert.Equal(fires, rule.Check(transaction, history) is not null);
}
