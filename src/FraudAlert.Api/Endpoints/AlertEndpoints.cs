using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using FraudAlert.Api.Security;
using FraudAlert.Domain.Alerts;
using FraudAlert.Domain.Rules;
using FraudAlert.Domain.Scoring;
using FraudAlert.Domain.Transactions;
using FraudAlert.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace FraudAlert.Api.Endpoints;

public sealed record AlertSummary(
    Guid Id,
    AlertStatus Status,
    AlertSeverity Severity,
    string TransactionId,
    int Score,
    decimal Amount,
    string? AssignedTo,
    DateTimeOffset CreatedAt);

/// <param name="Next">Pass as <c>before</c> to get the next page; null on the last page.</param>
public sealed record AlertPage(IReadOnlyList<AlertSummary> Items, Guid? Next);

public sealed record AlertTransaction(
    string TransactionId,
    string CustomerId,
    TransactionType Type,
    Channel Channel,
    decimal Amount,
    DateTimeOffset OccurredAt,
    string? DeviceId,
    string? Beneficiary,
    string? MerchantCategoryCode,
    Decision Decision,
    int Score,
    double? ModelProbability,
    IReadOnlyList<Signal> Signals);

public sealed record AlertEventResponse(AlertEventType Type, string Actor, string? Note, DateTimeOffset At);

/// <param name="Version">Send it back with a change; if someone else changed the alert meanwhile you get a 409.</param>
public sealed record AlertDetail(
    Guid Id,
    AlertStatus Status,
    AlertSeverity Severity,
    AlertOutcome? Outcome,
    string? AssignedTo,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt,
    uint Version,
    AlertTransaction Transaction,
    IReadOnlyList<AlertEventResponse> History);

public sealed record AssignRequest
{
    [JsonRequired]
    public required uint Version { get; init; }
}

public sealed record CloseRequest
{
    [JsonRequired]
    public required uint Version { get; init; }

    [JsonRequired]
    public required AlertOutcome Outcome { get; init; }

    /// <summary>Why. Mandatory: an audit trail without reasons is not worth much.</summary>
    [JsonRequired, StringLength(1000, MinimumLength = 10)]
    public required string Note { get; init; }
}

public static class AlertEndpoints
{
    public static void MapAlerts(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/alerts").RequireAuthorization(Policies.Review).WithTags("Alerts");
        group.MapGet("/", ListAsync).WithSummary("List alerts, newest first");
        group.MapGet("/{id:guid}", GetAsync).WithSummary("One alert with its transaction, reasons and history");
        group.MapPost("/{id:guid}/assign", AssignAsync).WithSummary("Take an alert")
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/{id:guid}/close", CloseAsync).WithSummary("Close an alert with an outcome")
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<Ok<AlertPage>> ListAsync(
        FraudDbContext db,
        CancellationToken ct,
        AlertStatus? status = null,
        Guid? before = null,
        [Range(1, 100)] int limit = 50)
    {
        // Ids are UUIDv7, so ordering by id is ordering by time, and paging stays fast however deep it goes.
        var rows = await db.Alerts.AsNoTracking()
            .Where(a => status == null || a.Status == status)
            .Where(a => before == null || a.Id < before)
            .OrderByDescending(a => a.Id)
            .Take(limit + 1)
            .Join(db.Transactions, a => a.TransactionId, t => t.Id, (a, t) => new { a, t })
            .OrderByDescending(x => x.a.Id)
            .Select(x => new AlertSummary(
                x.a.Id, x.a.Status, x.a.Severity, x.t.ExternalId, x.t.Score, x.t.Amount, x.a.AssignedTo, x.a.CreatedAt))
            .ToListAsync(ct);

        var items = rows.Take(limit).ToList();
        return TypedResults.Ok(new AlertPage(items, rows.Count > limit ? items[^1].Id : null));
    }

    private static async Task<Results<Ok<AlertDetail>, NotFound>> GetAsync(
        Guid id, FraudDbContext db, CancellationToken ct)
    {
        var alert = await FindAsync(db, id, ct);
        return alert is null ? TypedResults.NotFound() : TypedResults.Ok(await ToDetailAsync(db, alert, ct));
    }

    private static Task<Results<Ok<AlertDetail>, NotFound, ProblemHttpResult>> AssignAsync(
        Guid id, AssignRequest request, FraudDbContext db, HttpContext http, TimeProvider clock, CancellationToken ct) =>
        ChangeAsync(db, id, request.Version, (alert, _) => alert.AssignTo(ActorOf(http), clock.GetUtcNow()), ct);

    private static Task<Results<Ok<AlertDetail>, NotFound, ProblemHttpResult>> CloseAsync(
        Guid id, CloseRequest request, FraudDbContext db, HttpContext http, TimeProvider clock, CancellationToken ct) =>
        ChangeAsync(db, id, request.Version, (alert, transaction) =>
        {
            alert.Close(ActorOf(http), request.Outcome, request.Note.Trim(), clock.GetUtcNow());

            // The analyst's verdict feeds back into the customer's profile.
            transaction.IsTrusted = request.Outcome == AlertOutcome.FalsePositive;
        }, ct);

    private static async Task<Results<Ok<AlertDetail>, NotFound, ProblemHttpResult>> ChangeAsync(
        FraudDbContext db, Guid id, uint version, Action<Alert, ScoredTransaction> change, CancellationToken ct)
    {
        var alert = await FindAsync(db, id, ct);
        if (alert is null)
        {
            return TypedResults.NotFound();
        }

        db.Entry(alert).Property(a => a.Version).OriginalValue = version;
        var transaction = await db.Transactions.SingleAsync(t => t.Id == alert.TransactionId, ct);
        try
        {
            if (alert.Version != version)
            {
                return StaleVersion();
            }

            change(alert, transaction);
            await db.SaveChangesAsync(ct);
        }
        catch (AlertWorkflowException e)
        {
            return TypedResults.Problem(e.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (DbUpdateConcurrencyException)
        {
            return StaleVersion();
        }

        return TypedResults.Ok(await ToDetailAsync(db, alert, ct));
    }

    private static ProblemHttpResult StaleVersion() => TypedResults.Problem(
        "Someone else changed this alert. Load it again.", statusCode: StatusCodes.Status409Conflict);

    private static string ActorOf(HttpContext http) => http.User.Identity!.Name!;

    private static Task<Alert?> FindAsync(FraudDbContext db, Guid id, CancellationToken ct) =>
        db.Alerts.Include(a => a.Events).SingleOrDefaultAsync(a => a.Id == id, ct);

    private static async Task<AlertDetail> ToDetailAsync(FraudDbContext db, Alert alert, CancellationToken ct)
    {
        var t = await db.Transactions.AsNoTracking().SingleAsync(x => x.Id == alert.TransactionId, ct);
        return new AlertDetail(
            alert.Id,
            alert.Status,
            alert.Severity,
            alert.Outcome,
            alert.AssignedTo,
            alert.CreatedAt,
            alert.ClosedAt,
            alert.Version,
            new AlertTransaction(
                t.ExternalId, t.CustomerId, t.Type, t.Channel, t.Amount, t.OccurredAt, t.DeviceId, t.BeneficiaryMasked,
                t.MerchantCategoryCode, t.Decision, t.Score, t.ModelProbability, t.Signals),
            [.. alert.Events.OrderBy(e => e.At).ThenBy(e => e.Id)
                .Select(e => new AlertEventResponse(e.Type, e.Actor, e.Note, e.At))]);
    }
}
