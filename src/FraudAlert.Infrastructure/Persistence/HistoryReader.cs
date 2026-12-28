using FraudAlert.Domain.Scoring;
using FraudAlert.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FraudAlert.Infrastructure.Persistence;

/// <summary>SQL counterpart of <see cref="CustomerHistory.Build"/>. Aggregation happens in the database.</summary>
public sealed class HistoryReader(FraudDbContext db, IOptions<ScoringOptions> options)
{
    private sealed record HourBucket(int Hour, int Count, double Sum, double SumOfSquares);

    public async Task<CustomerHistory> ReadAsync(Transaction current, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(current);

        var timeZone = options.Value.TimeZone;
        var now = current.OccurredAt.ToUniversalTime();
        var baselineFrom = now - CustomerHistory.BaselineWindow;
        var recentFrom = now - CustomerHistory.RecentWindow;

        var ofCustomer = db.Transactions.AsNoTracking()
            .Where(t => t.CustomerId == current.CustomerId && t.OccurredAt <= now);

        var buckets = await db.Database.SqlQuery<HourBucket>($"""
            select extract(hour from occurred_at at time zone {timeZone})::int as hour,
                   count(*)::int as count,
                   sum(amount)::float8 as sum,
                   sum(amount * amount)::float8 as sum_of_squares
            from transactions
            where customer_id = {current.CustomerId}
              and is_trusted
              and occurred_at between {baselineFrom} and {now}
            group by 1
            """).ToListAsync(ct);

        var recent = await ofCustomer
            .Where(t => t.OccurredAt >= recentFrom)
            .OrderByDescending(t => t.OccurredAt)
            .Take(CustomerHistory.MaxRecentTransactions)
            .ToListAsync(ct);

        var lastLocated = current.Location is null
            ? null
            : await ofCustomer
                .Where(t => t.IsTrusted && t.Latitude != null && t.Longitude != null)
                .OrderByDescending(t => t.OccurredAt)
                .Select(t => new LocatedAt(new GeoPoint(t.Latitude!.Value, t.Longitude!.Value), t.OccurredAt))
                .FirstOrDefaultAsync(ct);

        var knownDevice = current.DeviceId is not null
            && await ofCustomer.AnyAsync(t => t.IsTrusted && t.DeviceId == current.DeviceId, ct);

        var knownBeneficiary = current.BeneficiaryHash is not null
            && await ofCustomer.AnyAsync(t => t.IsTrusted && t.BeneficiaryHash == current.BeneficiaryHash, ct);

        var otherSenders = current.BeneficiaryHash is null
            ? 0
            : await db.Transactions
                .Where(t => t.BeneficiaryHash == current.BeneficiaryHash
                            && t.OccurredAt >= recentFrom && t.OccurredAt <= now
                            && t.CustomerId != current.CustomerId)
                .Select(t => t.CustomerId)
                .Distinct()
                .CountAsync(ct);

        var blocked = await db.Blocklist
            .Where(b => (b.Kind == BlocklistKind.Device && b.Value == current.DeviceId)
                        || (b.Kind == BlocklistKind.Beneficiary && b.Value == current.BeneficiaryHash))
            .Select(b => b.Kind)
            .ToListAsync(ct);

        var byHour = new int[24];
        foreach (var bucket in buckets)
        {
            byHour[bucket.Hour] = bucket.Count;
        }

        var count = byHour.Sum();
        var mean = count == 0 ? 0 : buckets.Sum(b => b.Sum) / count;
        var variance = count == 0 ? 0 : buckets.Sum(b => b.SumOfSquares) / count - mean * mean;

        return new CustomerHistory
        {
            TrustedCount = count,
            TrustedMeanAmount = mean,
            TrustedStdDevAmount = Math.Sqrt(Math.Max(0, variance)),
            TrustedCountByHour = byHour,
            LocalHour = CustomerHistory.LocalHourOf(now, TimeZoneInfo.FindSystemTimeZoneById(timeZone)),
            IsKnownDevice = knownDevice,
            IsKnownBeneficiary = knownBeneficiary,
            Recent = [.. recent.Select(t => t.ToDomain())],
            LastLocated = lastLocated,
            OtherSendersToBeneficiary = otherSenders,
            IsDeviceBlocked = blocked.Contains(BlocklistKind.Device),
            IsBeneficiaryBlocked = blocked.Contains(BlocklistKind.Beneficiary),
        };
    }
}
