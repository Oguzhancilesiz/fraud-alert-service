namespace FraudAlert.Domain.Transactions;

/// <summary>An earlier transaction of the same customer.</summary>
/// <param name="IsTrusted">
/// True when the transaction was approved, or an analyst cleared it. Only trusted transactions shape the customer's
/// baseline, so a fraudster cannot "teach" the profile that their device or amounts are normal.
/// </param>
public sealed record PastTransaction(Transaction Transaction, bool IsTrusted);

public sealed record LocatedAt(GeoPoint Location, DateTimeOffset OccurredAt);

/// <summary>Everything the rules may know about the past at the moment a transaction is scored.</summary>
public sealed record CustomerHistory
{
    public static readonly TimeSpan BaselineWindow = TimeSpan.FromDays(90);
    public static readonly TimeSpan RecentWindow = TimeSpan.FromHours(24);
    public const int MaxRecentTransactions = 500;

    public required int TrustedCount { get; init; }
    public required double TrustedMeanAmount { get; init; }
    public required double TrustedStdDevAmount { get; init; }

    /// <summary>Trusted transactions per local hour of day (24 buckets).</summary>
    public required IReadOnlyList<int> TrustedCountByHour { get; init; }

    /// <summary>Local hour of day of the transaction being scored.</summary>
    public required int LocalHour { get; init; }

    public required bool IsKnownDevice { get; init; }
    public required bool IsKnownBeneficiary { get; init; }

    /// <summary>All transactions in the last 24 hours, trusted or not, newest first.</summary>
    public required IReadOnlyList<Transaction> Recent { get; init; }

    /// <summary>
    /// Last place seen in a trusted transaction. A flagged one does not count: otherwise the second use of a cloned card
    /// abroad would look normal, because the first one was abroad too.
    /// </summary>
    public LocatedAt? LastLocated { get; init; }

    /// <summary>Distinct other customers who paid the same beneficiary in the last 24 hours.</summary>
    public required int OtherSendersToBeneficiary { get; init; }

    public required bool IsDeviceBlocked { get; init; }
    public required bool IsBeneficiaryBlocked { get; init; }

    /// <summary>Share of trusted activity within one hour either side of the current hour.</summary>
    public double LocalHourShare
    {
        get
        {
            if (TrustedCount == 0)
            {
                return 0;
            }

            var near = TrustedCountByHour[(LocalHour + 23) % 24]
                       + TrustedCountByHour[LocalHour]
                       + TrustedCountByHour[(LocalHour + 1) % 24];
            return (double)near / TrustedCount;
        }
    }

    public IEnumerable<Transaction> RecentWithin(Transaction current, TimeSpan window) =>
        Recent.Where(t => t.OccurredAt >= current.OccurredAt - window);

    /// <summary>
    /// Speed needed to get from the last known location to this one, in km/h, or null when it cannot be computed.
    /// </summary>
    public (double DistanceKm, double SpeedKmh)? TravelTo(Transaction current)
    {
        ArgumentNullException.ThrowIfNull(current);

        if (current.Location is null || LastLocated is null)
        {
            return null;
        }

        var distance = LastLocated.Location.DistanceKmTo(current.Location);

        // One minute is the finest resolution that makes sense: clocks of two terminals are never exactly in step.
        var hours = Math.Max((current.OccurredAt - LastLocated.OccurredAt).TotalHours, 1.0 / 60);
        return (distance, distance / hours);
    }

    /// <summary>
    /// Builds the history from a list of past transactions. The service computes the same values in SQL; an integration
    /// test keeps the two in step, so the model is trained on exactly what it sees in production.
    /// </summary>
    public static CustomerHistory Build(
        Transaction current,
        IEnumerable<PastTransaction> past,
        TimeZoneInfo timeZone,
        int otherSendersToBeneficiary = 0,
        bool isDeviceBlocked = false,
        bool isBeneficiaryBlocked = false)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(past);
        ArgumentNullException.ThrowIfNull(timeZone);

        var earlier = past.Where(p => p.Transaction.OccurredAt <= current.OccurredAt).ToList();
        var trusted = earlier.Where(p => p.IsTrusted).Select(p => p.Transaction).ToList();
        var baseline = trusted.Where(t => t.OccurredAt >= current.OccurredAt - BaselineWindow).ToList();

        var byHour = new int[24];
        foreach (var t in baseline)
        {
            byHour[LocalHourOf(t.OccurredAt, timeZone)]++;
        }

        var mean = baseline.Count == 0 ? 0 : baseline.Average(t => (double)t.Amount);
        var variance = baseline.Count == 0 ? 0 : baseline.Average(t => Math.Pow((double)t.Amount - mean, 2));

        return new CustomerHistory
        {
            TrustedCount = baseline.Count,
            TrustedMeanAmount = mean,
            TrustedStdDevAmount = Math.Sqrt(variance),
            TrustedCountByHour = byHour,
            LocalHour = LocalHourOf(current.OccurredAt, timeZone),
            IsKnownDevice = current.DeviceId is not null && trusted.Exists(t => t.DeviceId == current.DeviceId),
            IsKnownBeneficiary = current.BeneficiaryHash is not null
                                 && trusted.Exists(t => t.BeneficiaryHash == current.BeneficiaryHash),
            Recent = [.. earlier
                .Select(p => p.Transaction)
                .Where(t => t.OccurredAt >= current.OccurredAt - RecentWindow)
                .OrderByDescending(t => t.OccurredAt)
                .Take(MaxRecentTransactions)],
            LastLocated = trusted
                .Where(t => t.Location is not null)
                .OrderByDescending(t => t.OccurredAt)
                .Select(t => new LocatedAt(t.Location!, t.OccurredAt))
                .FirstOrDefault(),
            OtherSendersToBeneficiary = otherSendersToBeneficiary,
            IsDeviceBlocked = isDeviceBlocked,
            IsBeneficiaryBlocked = isBeneficiaryBlocked,
        };
    }

    public static int LocalHourOf(DateTimeOffset instant, TimeZoneInfo timeZone) =>
        TimeZoneInfo.ConvertTime(instant, timeZone).Hour;
}
