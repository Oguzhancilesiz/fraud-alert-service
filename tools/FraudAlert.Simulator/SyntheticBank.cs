using System.Globalization;
using FraudAlert.Domain.Transactions;

namespace FraudAlert.Simulator;

/// <param name="Scenario">Name of the fraud scenario, or null for a normal transaction.</param>
public sealed record SyntheticEvent(Transaction Transaction, string? Iban, string? Scenario)
{
    public bool IsFraud => Scenario is not null;

    /// <summary>One attack: everything done to one victim, or all payments into one mule account.</summary>
    public string? Attack => Scenario switch
    {
        null => null,
        "mule_account" => $"{Scenario}:{Iban}",
        _ => $"{Scenario}:{Transaction.CustomerId}",
    };
}

/// <summary>
/// Invents a small bank: customers with habits, plus fraud scenarios hidden among them. Same seed, same data.
/// No real person, account or transaction was used; the IBANs carry a valid checksum but a bank code nobody owns.
/// </summary>
public sealed class SyntheticBank(int seed, int customers, int days, DateTimeOffset end)
{
    private const double FraudVictimShare = 0.12;
    private static readonly TimeSpan IstanbulOffset = TimeSpan.FromHours(3);

    private static readonly (GeoPoint Location, int Weight)[] Cities =
    [
        (new(41.01, 28.98), 45), // Istanbul
        (new(39.93, 32.86), 20), // Ankara
        (new(38.42, 27.14), 15), // Izmir
        (new(36.90, 30.70), 10), // Antalya
        (new(37.00, 35.32), 10), // Adana
    ];

    private static readonly GeoPoint[] FarAway = [new(51.51, -0.13), new(40.71, -74.01), new(1.35, 103.82), new(-23.55, -46.63)];
    private static readonly string[] EverydayMerchants = ["5411", "5812", "5541", "5912", "5651", "4111", "5732"];

    // CA5394: a predictable generator is the point here; nothing is being secured.
#pragma warning disable CA5394
    private readonly Random _random = new(seed);
    private readonly List<SyntheticEvent> _events = [];
    private int _sequence;

    private sealed record Customer(
        string Id, double TypicalAmount, int BusiestHour, GeoPoint Home, string[] Devices, string[] Beneficiaries);

    public IReadOnlyList<SyntheticEvent> Generate()
    {
        _events.Clear();
        var people = Enumerable.Range(1, customers).Select(NewCustomer).ToList();
        foreach (var customer in people)
        {
            LiveNormally(customer);
        }

        var victims = people.Where(_ => _random.NextDouble() < FraudVictimShare).ToList();
        foreach (var victim in victims)
        {
            switch (_random.Next(4))
            {
                case 0: TakeOverAccount(victim); break;
                case 1: TestStolenCard(victim); break;
                case 2: CloneCard(victim); break;
                default: SplitTransfers(victim); break;
            }
        }

        for (var i = 0; i < Math.Max(1, customers / 150); i++)
        {
            CollectInMuleAccount(people);
        }

        return [.. _events.OrderBy(e => e.Transaction.OccurredAt).ThenBy(e => e.Transaction.Id, StringComparer.Ordinal)];
    }

    private Customer NewCustomer(int number) => new(
        $"C{seed}-{number:00000}",
        Math.Exp(Normal(6.0, 0.6)),
        _random.Next(11, 21),
        PickCity(),
        [.. Enumerable.Range(0, _random.Next(1, 3)).Select(_ => NewDevice())],
        [.. Enumerable.Range(0, _random.Next(2, 6)).Select(_ => NewIban())]);

    private void LiveNormally(Customer c)
    {
        var perDay = 0.5 + _random.NextDouble() * 1.5;
        for (var day = 0; day < days; day++)
        {
            for (var n = Poisson(perDay); n > 0; n--)
            {
                var at = At(day, NormalHour(c));
                var amount = c.TypicalAmount * Math.Exp(Normal(0, 0.6));
                if (_random.NextDouble() < 0.25)
                {
                    // People do pay new people, sometimes a lot: that is what makes detection hard.
                    var isNew = _random.NextDouble() < 0.08;
                    var multiple = _random.NextDouble() < 0.03 ? 15 : 2;
                    Add(c, TransactionType.Transfer, Channel.MobileApp, amount * multiple, at,
                        device: EverydayDevice(c), iban: isNew ? NewIban() : Pick(c.Beneficiaries));
                }
                else if (_random.NextDouble() < 0.15)
                {
                    Add(c, TransactionType.CashWithdrawal, Channel.Atm, Math.Round(amount / 50) * 50 + 50, at, location: Near(c.Home));
                }
                else
                {
                    var big = _random.NextDouble() < 0.01 ? 12 : 1;
                    Add(c, TransactionType.CardPurchase, Channel.Pos, amount * big, at,
                        mcc: _random.NextDouble() < 0.01 ? "7995" : Pick(EverydayMerchants), location: Near(c.Home));
                }
            }
        }
    }

    /// <summary>New device, new beneficiaries, large amounts, at night.</summary>
    private void TakeOverAccount(Customer c)
    {
        var at = At(LateDay(), 1 + _random.NextDouble() * 4);
        var device = NewDevice();
        for (var i = _random.Next(1, 4); i > 0; i--)
        {
            Add(c, TransactionType.Transfer, Channel.MobileApp, 10_000 + _random.Next(60_000), at,
                device: device, iban: NewIban(), scenario: "account_takeover");
            at = at.AddMinutes(1 + _random.NextDouble() * 6);
        }
    }

    /// <summary>Tiny purchases to see whether the card works, then the real one.</summary>
    private void TestStolenCard(Customer c)
    {
        var at = At(LateDay(), NormalHour(c));
        var device = NewDevice();
        for (var i = _random.Next(3, 7); i > 0; i--)
        {
            Add(c, TransactionType.CardPurchase, Channel.ECommerce, 1 + _random.NextDouble() * 15, at,
                device: device, mcc: "5816", scenario: "card_testing");
            at = at.AddMinutes(0.5 + _random.NextDouble() * 3);
        }

        Add(c, TransactionType.CardPurchase, Channel.ECommerce, 4_000 + _random.Next(20_000), at,
            device: device, mcc: "5732", scenario: "card_testing");
    }

    /// <summary>The real card is used at home; minutes later a copy is used on another continent.</summary>
    private void CloneCard(Customer c)
    {
        var at = At(LateDay(), NormalHour(c));
        Add(c, TransactionType.CardPurchase, Channel.Pos, c.TypicalAmount, at, mcc: "5411", location: Near(c.Home));
        var abroad = Pick(FarAway);
        for (var i = _random.Next(1, 4); i > 0; i--)
        {
            at = at.AddMinutes(10 + _random.NextDouble() * 50);
            Add(c, TransactionType.CardPurchase, Channel.Pos, 1_500 + _random.Next(10_000), at,
                mcc: _random.NextDouble() < 0.2 ? "6051" : "5732", location: Near(abroad), scenario: "cloned_card");
        }
    }

    /// <summary>One large sum cut into pieces that each stay below a limit.</summary>
    private void SplitTransfers(Customer c)
    {
        var at = At(LateDay(), 9 + _random.NextDouble() * 4);
        for (var i = _random.Next(3, 6); i > 0; i--)
        {
            Add(c, TransactionType.Transfer, Channel.InternetBanking, 82_000 + _random.Next(17_000), at,
                device: EverydayDevice(c), iban: NewIban(), scenario: "structuring");
            at = at.AddMinutes(20 + _random.NextDouble() * 100);
        }
    }

    /// <summary>Several deceived customers pay the same account on the same day.</summary>
    private void CollectInMuleAccount(List<Customer> people)
    {
        var mule = NewIban();
        var day = LateDay();
        foreach (var c in people.OrderBy(_ => _random.Next()).Take(_random.Next(7, 13)))
        {
            Add(c, TransactionType.Transfer, Channel.MobileApp, 2_000 + _random.Next(12_000), At(day, 9 + _random.NextDouble() * 11),
                device: EverydayDevice(c), iban: mule, scenario: "mule_account");
        }
    }

    private void Add(
        Customer c, TransactionType type, Channel channel, double amount, DateTimeOffset at,
        string? device = null, string? iban = null, string? mcc = null, GeoPoint? location = null, string? scenario = null)
    {
        _events.Add(new SyntheticEvent(
            new Transaction
            {
                Id = $"T{seed}-{++_sequence:0000000}",
                CustomerId = c.Id,
                Type = type,
                Channel = channel,
                Amount = Math.Round((decimal)Math.Max(1, amount), 2),
                OccurredAt = at,
                DeviceId = device,
                BeneficiaryHash = iban,
                MerchantCategoryCode = mcc,
                Location = location,
            },
            iban,
            scenario));
    }

    /// <summary>Usually a device the customer owns; now and then a brand-new phone.</summary>
    private string EverydayDevice(Customer c) => _random.NextDouble() < 0.01 ? NewDevice() : Pick(c.Devices);

    private DateTimeOffset At(int day, double hour)
    {
        var midnight = new DateTimeOffset(end.ToOffset(IstanbulOffset).Date, IstanbulOffset).AddDays(day - days);
        return midnight.AddSeconds(Math.Round(hour * 3600));
    }

    /// <summary>Fraud happens in the last quarter, once customers have a history to compare with.</summary>
    private int LateDay() => days - 1 - _random.Next(Math.Max(1, days / 4));

    private double NormalHour(Customer c) => Math.Clamp(Normal(c.BusiestHour, 3), 0, 23.99);

    private string NewDevice() => $"dev-{_random.NextInt64():x16}";

    private string NewIban()
    {
        // 99999 is not an assigned Turkish bank code.
        var account = "99999" + "0" + string.Concat(Enumerable.Range(0, 16).Select(_ => _random.Next(10)));
        var remainder = 0;
        foreach (var digit in account + "292700") // "TR00" with T=29, R=27
        {
            remainder = (remainder * 10 + (digit - '0')) % 97;
        }

        return string.Create(CultureInfo.InvariantCulture, $"TR{98 - remainder:00}{account}");
    }

    private GeoPoint Near(GeoPoint p) => new(
        Math.Round(p.Latitude + (_random.NextDouble() - 0.5) * 0.3, 4),
        Math.Round(p.Longitude + (_random.NextDouble() - 0.5) * 0.3, 4));

    private GeoPoint PickCity()
    {
        var roll = _random.Next(Cities.Sum(c => c.Weight));
        foreach (var (location, weight) in Cities)
        {
            if ((roll -= weight) < 0)
            {
                return location;
            }
        }

        return Cities[0].Location;
    }

    private T Pick<T>(IReadOnlyList<T> items) => items[_random.Next(items.Count)];

    private double Normal(double mean, double stdDev) =>
        mean + stdDev * Math.Sqrt(-2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble());

    private int Poisson(double mean)
    {
        var limit = Math.Exp(-mean);
        var count = 0;
        for (var p = _random.NextDouble(); p > limit; p *= _random.NextDouble())
        {
            count++;
        }

        return count;
    }
#pragma warning restore CA5394
}
