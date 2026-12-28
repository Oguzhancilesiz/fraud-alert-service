using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using FraudAlert.Api.Security;
using FraudAlert.Domain.Rules;
using FraudAlert.Domain.Scoring;
using FraudAlert.Domain.Transactions;
using FraudAlert.Infrastructure;
using FraudAlert.Infrastructure.Persistence;
using FraudAlert.Infrastructure.Privacy;
using Microsoft.AspNetCore.Http.HttpResults;

namespace FraudAlert.Api.Endpoints;

public sealed record LocationRequest(
    [property: Range(-90.0, 90.0)] double Latitude,
    [property: Range(-180.0, 180.0)] double Longitude);

public sealed record ScoreRequest : IValidatableObject
{
    public const string IdPattern = "^[A-Za-z0-9._:-]{1,64}$";
    private const string SupportedCurrency = "TRY";

    /// <summary>Your id for this transaction. Sending the same one again returns the first answer.</summary>
    [JsonRequired, RegularExpression(IdPattern)]
    public required string TransactionId { get; init; }

    /// <summary>An opaque customer reference. Never a national id or card number.</summary>
    [JsonRequired, RegularExpression(IdPattern)]
    public required string CustomerId { get; init; }

    [JsonRequired]
    public required TransactionType Type { get; init; }

    [JsonRequired]
    public required Channel Channel { get; init; }

    [JsonRequired]
    public required decimal Amount { get; init; }

    [JsonRequired]
    public required string Currency { get; init; }

    [JsonRequired]
    public required DateTimeOffset OccurredAt { get; init; }

    [StringLength(128, MinimumLength = 1)]
    public string? DeviceId { get; init; }

    /// <summary>Required for transfers. Only a keyed hash and a masked form are stored.</summary>
    [StringLength(42)]
    public string? BeneficiaryIban { get; init; }

    [RegularExpression("^[0-9]{4}$")]
    public string? MerchantCategoryCode { get; init; }

    public LocationRequest? Location { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Amount is <= 0 or > 1_000_000_000_000 || decimal.Round(Amount, 2) != Amount)
        {
            yield return new ValidationResult(
                "Amount must be positive with at most two decimals.", [nameof(Amount)]);
        }

        if (Currency != SupportedCurrency)
        {
            yield return new ValidationResult($"Only {SupportedCurrency} is supported.", [nameof(Currency)]);
        }

        if (BeneficiaryIban is not null && !Iban.TryParse(BeneficiaryIban, out _))
        {
            yield return new ValidationResult("The IBAN is not valid.", [nameof(BeneficiaryIban)]);
        }

        if (Type == TransactionType.Transfer && BeneficiaryIban is null)
        {
            yield return new ValidationResult("A transfer needs a beneficiary IBAN.", [nameof(BeneficiaryIban)]);
        }
    }
}

public sealed record ScoreResponse(
    string TransactionId,
    Decision Decision,
    int Score,
    IReadOnlyList<Signal> Signals,
    double? ModelProbability,
    string? ModelVersion,
    Guid? AlertId,
    DateTimeOffset ScoredAt)
{
    public static ScoreResponse From(ScoredTransaction t, Guid? alertId) => new(
        t.ExternalId, t.Decision, t.Score, t.Signals, t.ModelProbability, t.ModelVersion, alertId, t.ScoredAt);
}

public static class ScoringEndpoints
{
    /// <summary>Set to <c>true</c> when the answer was stored earlier and nothing was scored again.</summary>
    public const string ReplayHeader = "X-Idempotent-Replay";

    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);

    public static void MapScoring(this IEndpointRouteBuilder api)
    {
        api.MapPost("/transactions/score", ScoreAsync)
            .RequireAuthorization(Policies.Score)
            .WithTags("Scoring")
            .WithSummary("Score a transaction")
            .WithDescription("Returns approve, review or decline with the reasons. Safe to retry with the same transactionId.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<Results<Ok<ScoreResponse>, ValidationProblem, ProblemHttpResult>> ScoreAsync(
        ScoreRequest request,
        ScoringService scoring,
        AccountHasher hasher,
        TimeProvider clock,
        HttpResponse response,
        CancellationToken ct)
    {
        if (request.OccurredAt > clock.GetUtcNow() + MaxClockSkew)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.OccurredAt)] = ["The transaction is in the future."],
            });
        }

        var iban = Iban.TryParse(request.BeneficiaryIban, out var parsed) ? parsed : null;
        var transaction = new Transaction
        {
            Id = request.TransactionId,
            CustomerId = request.CustomerId,
            Type = request.Type,
            Channel = request.Channel,
            Amount = request.Amount,
            OccurredAt = request.OccurredAt,
            DeviceId = request.DeviceId,
            BeneficiaryHash = iban is null ? null : hasher.Hash(iban),
            MerchantCategoryCode = request.MerchantCategoryCode,
            Location = request.Location is { } l ? new GeoPoint(l.Latitude, l.Longitude) : null,
        };

        switch (await scoring.ScoreAsync(transaction, iban?.Masked, ct))
        {
            case ScoreResult.Scored scored:
                response.Headers[ReplayHeader] = scored.IsReplay ? "true" : "false";
                return TypedResults.Ok(ScoreResponse.From(scored.Transaction, scored.AlertId));

            case ScoreResult.IdReused:
                return TypedResults.Problem(
                    "This transactionId was already used for a transaction with different content.",
                    statusCode: StatusCodes.Status409Conflict);

            default:
                response.Headers.RetryAfter = "1";
                return TypedResults.Problem(
                    "Another transaction of this customer is being scored. Try again.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
