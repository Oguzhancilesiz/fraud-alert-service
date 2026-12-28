using FraudAlert.Domain.Transactions;

namespace FraudAlert.UnitTests;

public class CustomerHistoryTests
{
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    private static CustomerHistory Build(Transaction current, params PastTransaction[] past) =>
        CustomerHistory.Build(current, past, Istanbul);

    private static PastTransaction Past(TimeSpan ago, bool trusted = true, decimal amount = 100, Func<Transaction, Transaction>? change = null)
    {
        var t = Given.Transfer with { Id = $"p{ago}", Amount = amount, OccurredAt = Given.Now - ago };
        return new PastTransaction(change?.Invoke(t) ?? t, trusted);
    }

    [Fact]
    public void Flagged_transactions_do_not_teach_the_profile()
    {
        var history = Build(Given.Transfer, Past(TimeSpan.FromHours(1), trusted: false, change: t => t with { Location = Given.London }));

        Assert.Equal(0, history.TrustedCount);
        Assert.False(history.IsKnownDevice);
        Assert.False(history.IsKnownBeneficiary);
        Assert.Null(history.LastLocated);
        Assert.Single(history.Recent); // but they do count for velocity
    }

    [Fact]
    public void Baseline_forgets_after_90_days_but_known_devices_are_remembered()
    {
        var history = Build(Given.Transfer, Past(TimeSpan.FromDays(91), amount: 9_000), Past(TimeSpan.FromDays(89), amount: 100));

        Assert.Equal(1, history.TrustedCount);
        Assert.Equal(100, history.TrustedMeanAmount);
        Assert.True(history.IsKnownDevice);
    }

    [Fact]
    public void Transactions_that_happen_later_are_invisible() =>
        Assert.Empty(Build(Given.Transfer, Past(TimeSpan.FromMinutes(-5))).Recent);

    [Fact]
    public void Hours_are_local_not_utc() =>
        Assert.Equal(1, Build(Given.Transfer with { OccurredAt = new(2026, 3, 10, 22, 30, 0, TimeSpan.Zero) }).LocalHour);

    [Fact]
    public void Mean_and_deviation()
    {
        var history = Build(Given.Transfer, Past(TimeSpan.FromDays(1), amount: 100), Past(TimeSpan.FromDays(2), amount: 300));
        Assert.Equal(200, history.TrustedMeanAmount);
        Assert.Equal(100, history.TrustedStdDevAmount, 6);
    }

    [Fact]
    public void Distance_between_Istanbul_and_Ankara_is_about_350_km() =>
        Assert.InRange(Given.Istanbul.DistanceKmTo(Given.Ankara), 340, 360);
}
