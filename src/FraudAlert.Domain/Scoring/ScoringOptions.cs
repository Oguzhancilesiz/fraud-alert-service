using System.ComponentModel.DataAnnotations;

namespace FraudAlert.Domain.Scoring;

public sealed record ScoringOptions : IValidatableObject
{
    public const string Section = "Scoring";

    [Range(1, 100)]
    public int ReviewThreshold { get; init; } = 40;

    [Range(1, 100)]
    public int DeclineThreshold { get; init; } = 80;

    /// <summary>Time zone in which "unusual hour" is judged.</summary>
    [Required]
    public string TimeZone { get; init; } = "Europe/Istanbul";

    public ModelOptions Model { get; init; } = new();

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ReviewThreshold >= DeclineThreshold)
        {
            yield return new ValidationResult("ReviewThreshold must be lower than DeclineThreshold.");
        }

        // The model may support a decision, never make one: a person must be able to see a rule behind every alert.
        if (Model.Points >= ReviewThreshold)
        {
            yield return new ValidationResult("Model.Points must be lower than ReviewThreshold.");
        }

        if (Model.MinProbability is <= 0 or >= 1)
        {
            yield return new ValidationResult("Model.MinProbability must be between 0 and 1.");
        }

        if (!TimeZoneInfo.TryFindSystemTimeZoneById(TimeZone, out _))
        {
            yield return new ValidationResult($"Unknown time zone '{TimeZone}'.");
        }
    }
}

public sealed record ModelOptions
{
    public bool Enabled { get; init; }
    public string Path { get; init; } = "Model/fraud-model.json";
    public double MinProbability { get; init; } = 0.8;
    public int Points { get; init; } = 25;
}
