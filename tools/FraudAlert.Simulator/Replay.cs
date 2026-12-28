using FraudAlert.Domain.Scoring;
using FraudAlert.Domain.Transactions;

namespace FraudAlert.Simulator;

public sealed record ReplayedEvent(SyntheticEvent Event, CustomerHistory History, RiskAssessment Assessment);

/// <summary>Runs a stream of events through the engine in memory, in time order, without a database.</summary>
public static class Replay
{
    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    public static IEnumerable<ReplayedEvent> Run(IEnumerable<SyntheticEvent> events, FraudEngine engine)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(engine);

        var byCustomer = new Dictionary<string, List<PastTransaction>>();
        var byBeneficiary = new Dictionary<string, List<Transaction>>();
        foreach (var e in events)
        {
            var t = e.Transaction;
            var past = GetOrAdd(byCustomer, t.CustomerId);
            var paid = t.BeneficiaryHash is null ? [] : GetOrAdd(byBeneficiary, t.BeneficiaryHash);
            var otherSenders = paid
                .Where(p => p.CustomerId != t.CustomerId && p.OccurredAt >= t.OccurredAt - CustomerHistory.RecentWindow)
                .Select(p => p.CustomerId)
                .Distinct()
                .Count();

            var history = CustomerHistory.Build(t, past, Istanbul, otherSenders);
            var assessment = engine.Assess(t, history);
            yield return new ReplayedEvent(e, history, assessment);

            // Assumes an analyst gets every alert right, which is the best case.
            past.Add(new PastTransaction(t, assessment.Decision == Decision.Approve || !e.IsFraud));
            paid.Add(t);
        }
    }

    private static List<T> GetOrAdd<T>(Dictionary<string, List<T>> map, string key)
    {
        if (!map.TryGetValue(key, out var list))
        {
            map[key] = list = [];
        }

        return list;
    }
}
