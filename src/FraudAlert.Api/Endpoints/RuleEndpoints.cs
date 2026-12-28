using FraudAlert.Api.Security;
using FraudAlert.Domain.Scoring;
using FraudAlert.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace FraudAlert.Api.Endpoints;

public sealed record RuleResponse(string Code, string Description, bool Enabled, int Points);

/// <param name="Precision">Confirmed fraud divided by closed alerts; null until an alert is closed.</param>
public sealed record RulePerformance(string Code, int Alerts, int ConfirmedFraud, int FalsePositives, double? Precision);

public static class RuleEndpoints
{
    public static void MapRules(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/rules").RequireAuthorization(Policies.Review).WithTags("Rules");
        group.MapGet("/", List).WithSummary("Rules in force and their points");
        group.MapGet("/performance", PerformanceAsync)
            .WithSummary("How often each rule was right, judged by analysts' outcomes");
    }

    private static Ok<IReadOnlyList<RuleResponse>> List(FraudEngine engine) =>
        TypedResults.Ok<IReadOnlyList<RuleResponse>>(
            [.. engine.Rules.Select(r => new RuleResponse(r.Code, r.Description, r.Settings.Enabled, r.Settings.Points))]);

    private sealed record Row(string Code, int Alerts, int Confirmed, int FalsePositives);

    private static async Task<Ok<List<RulePerformance>>> PerformanceAsync(FraudDbContext db, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<Row>($"""
            select s ->> 'code' as code,
                   count(*)::int as alerts,
                   count(*) filter (where a.outcome = 'ConfirmedFraud')::int as confirmed,
                   count(*) filter (where a.outcome = 'FalsePositive')::int as false_positives
            from alerts a
            join transactions t on t.id = a.transaction_id
            cross join lateral jsonb_array_elements(t.signals) s
            group by 1
            """).ToListAsync(ct);

        return TypedResults.Ok(rows
            .OrderByDescending(r => r.Alerts).ThenBy(r => r.Code, StringComparer.Ordinal)
            .Select(r =>
            {
                var closed = r.Confirmed + r.FalsePositives;
                return new RulePerformance(
                    r.Code, r.Alerts, r.Confirmed, r.FalsePositives,
                    closed == 0 ? null : Math.Round((double)r.Confirmed / closed, 3));
            })
            .ToList());
    }
}
