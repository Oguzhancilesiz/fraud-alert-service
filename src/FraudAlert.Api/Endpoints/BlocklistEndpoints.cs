using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using FraudAlert.Api.Security;
using FraudAlert.Domain.Transactions;
using FraudAlert.Infrastructure.Persistence;
using FraudAlert.Infrastructure.Privacy;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FraudAlert.Api.Endpoints;

public sealed record BlockRequest : IValidatableObject
{
    [JsonRequired]
    public required BlocklistKind Kind { get; init; }

    /// <summary>A device id, or a beneficiary IBAN.</summary>
    [JsonRequired, StringLength(128, MinimumLength = 1)]
    public required string Value { get; init; }

    [JsonRequired, StringLength(500, MinimumLength = 10)]
    public required string Reason { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Kind == BlocklistKind.Beneficiary && !Iban.TryParse(Value, out _))
        {
            yield return new ValidationResult("The IBAN is not valid.", [nameof(Value)]);
        }
    }
}

public sealed record BlocklistResponse(
    Guid Id, BlocklistKind Kind, string Value, string Reason, string CreatedBy, DateTimeOffset CreatedAt)
{
    public static BlocklistResponse From(BlocklistEntry e) =>
        new(e.Id, e.Kind, e.DisplayValue, e.Reason, e.CreatedBy, e.CreatedAt);
}

public static class BlocklistEndpoints
{
    private const int MaxListed = 500;

    public static void MapBlocklist(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/blocklist").RequireAuthorization(Policies.Administer).WithTags("Blocklist");
        group.MapGet("/", ListAsync).WithSummary("Blocked devices and accounts, newest first (latest 500)");
        group.MapPost("/", AddAsync).WithSummary("Block a device or an account")
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapDelete("/{id:guid}", RemoveAsync).WithSummary("Remove an entry");
    }

    private static async Task<Ok<List<BlocklistResponse>>> ListAsync(FraudDbContext db, CancellationToken ct)
    {
        var entries = await db.Blocklist.AsNoTracking().OrderByDescending(e => e.Id).Take(MaxListed).ToListAsync(ct);
        return TypedResults.Ok(entries.Select(BlocklistResponse.From).ToList());
    }

    private static async Task<Results<Created<BlocklistResponse>, ProblemHttpResult>> AddAsync(
        BlockRequest request, FraudDbContext db, AccountHasher hasher, HttpContext http, TimeProvider clock,
        CancellationToken ct)
    {
        var iban = request.Kind == BlocklistKind.Beneficiary && Iban.TryParse(request.Value, out var parsed)
            ? parsed
            : null;
        var entry = new BlocklistEntry
        {
            Kind = request.Kind,
            Value = iban is null ? request.Value : hasher.Hash(iban),
            DisplayValue = iban is null ? request.Value : iban.Masked,
            Reason = request.Reason.Trim(),
            CreatedBy = http.User.Identity!.Name!,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Blocklist.Add(entry);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return TypedResults.Problem("Already on the blocklist.", statusCode: StatusCodes.Status409Conflict);
        }

        return TypedResults.Created($"/api/v1/blocklist/{entry.Id}", BlocklistResponse.From(entry));
    }

    private static async Task<Results<NoContent, NotFound>> RemoveAsync(
        Guid id, FraudDbContext db, HttpContext http, TimeProvider clock, CancellationToken ct)
    {
        var removedBy = http.User.Identity!.Name!;
        var removedAt = clock.GetUtcNow();
        var changed = await db.Blocklist.Where(e => e.Id == id).ExecuteUpdateAsync(
            set => set.SetProperty(e => e.RemovedBy, removedBy).SetProperty(e => e.RemovedAt, removedAt), ct);
        return changed == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }
}
