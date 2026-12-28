using FraudAlert.Domain.Scoring;
using FraudAlert.Domain.Transactions;
using FraudAlert.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using static FraudAlert.IntegrationTests.Requests;

namespace FraudAlert.IntegrationTests;

public class PersistenceTests(ServiceFixture service)
{
    [Fact]
    public async Task Migrations_match_the_model() =>
        Assert.False(await service.WithDatabaseAsync(db => Task.FromResult(db.Database.HasPendingModelChanges())));

    /// <summary>
    /// The model is trained on history built in memory and served with history built in SQL. If the two ever differ,
    /// the model silently sees something else than it learned. This compares them on random data.
    /// </summary>
    [Fact]
    public async Task History_from_sql_equals_history_from_memory()
    {
#pragma warning disable CA5394 // repeatable test data
        var random = new Random(42);
        var customer = NewId("C");
        var now = new DateTimeOffset(2026, 3, 10, 11, 0, 0, TimeSpan.Zero);
        var past = Enumerable.Range(0, 400).Select(i => new PastTransaction(
            new Transaction
            {
                Id = $"{customer}-{i}",
                CustomerId = customer,
                Type = random.Next(2) == 0 ? TransactionType.Transfer : TransactionType.CardPurchase,
                Channel = Channel.MobileApp,
                Amount = Math.Round((decimal)(random.NextDouble() * 5_000) + 1, 2),
                // Reaches past the 90-day window, and a little into the future.
                OccurredAt = now.AddSeconds(-random.Next(-3_600, 110 * 86_400)),
                DeviceId = $"d{random.Next(6)}",
                BeneficiaryHash = $"b{random.Next(40)}",
                Location = random.Next(3) == 0 ? new GeoPoint(random.Next(-80, 80), random.Next(-170, 170)) : null,
            },
            IsTrusted: random.Next(5) > 0)).ToList();

        await service.WithDatabaseAsync(async db =>
        {
            db.Transactions.AddRange(past.Select(ToRecord));
            return await db.SaveChangesAsync(Ct);
        });

        var options = Options.Create(new ScoringOptions());
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);
        for (var i = 0; i < 25; i++)
        {
            var current = past[0].Transaction with
            {
                Id = "current",
                OccurredAt = now.AddHours(-random.Next(0, 72)),
                DeviceId = $"d{random.Next(8)}",
                BeneficiaryHash = $"b{random.Next(60)}",
                Location = new GeoPoint(41, 29),
            };

            var expected = CustomerHistory.Build(current, past, timeZone);
            var actual = await service.WithDatabaseAsync(db => new HistoryReader(db, options).ReadAsync(current, Ct));

            Assert.Equal(expected.TrustedCountByHour, actual.TrustedCountByHour);
            Assert.Equal(expected.Recent, actual.Recent);
            Assert.Equal(expected.TrustedMeanAmount, actual.TrustedMeanAmount, 6);
            Assert.Equal(expected.TrustedStdDevAmount, actual.TrustedStdDevAmount, 6);
            Assert.Equal(Comparable(expected), Comparable(actual));
        }
#pragma warning restore CA5394
    }

    private static object Comparable(CustomerHistory h) =>
        (h.TrustedCount, h.LocalHour, h.IsKnownDevice, h.IsKnownBeneficiary, h.LastLocated, h.OtherSendersToBeneficiary);

    private static ScoredTransaction ToRecord(PastTransaction p) => new()
    {
        Id = Guid.CreateVersion7(),
        ExternalId = p.Transaction.Id,
        RequestHash = "",
        CustomerId = p.Transaction.CustomerId,
        Type = p.Transaction.Type,
        Channel = p.Transaction.Channel,
        Amount = p.Transaction.Amount,
        OccurredAt = p.Transaction.OccurredAt,
        DeviceId = p.Transaction.DeviceId,
        BeneficiaryHash = p.Transaction.BeneficiaryHash,
        Latitude = p.Transaction.Location?.Latitude,
        Longitude = p.Transaction.Location?.Longitude,
        ScoredAt = p.Transaction.OccurredAt,
        Score = 0,
        Decision = p.IsTrusted ? Decision.Approve : Decision.Review,
        Signals = [],
        IsTrusted = p.IsTrusted,
    };
}
