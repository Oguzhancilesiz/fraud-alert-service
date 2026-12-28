using System.Globalization;
using FraudAlert.Domain.Model;
using FraudAlert.Domain.Rules;
using FraudAlert.Domain.Transactions;

namespace FraudAlert.Domain.Scoring;

public enum Decision
{
    Approve,
    Review,
    Decline,
}

public sealed record RiskAssessment(
    int Score,
    Decision Decision,
    IReadOnlyList<Signal> Signals,
    double? ModelProbability,
    string? ModelVersion);

/// <summary>Runs every enabled rule, adds the optional model signal and turns the total into a decision.</summary>
public sealed class FraudEngine(IReadOnlyList<IFraudRule> rules, ScoringOptions options, FraudModel? model = null)
{
    public const string ModelSignalCode = "MODEL";
    public const int MaxScore = 100;

    public IReadOnlyList<IFraudRule> Rules { get; } = rules;

    public RiskAssessment Assess(Transaction transaction, CustomerHistory history)
    {
        var signals = new List<Signal>();
        foreach (var rule in Rules.Where(r => r.Settings.Enabled))
        {
            if (rule.Check(transaction, history) is { } reason)
            {
                signals.Add(new Signal(rule.Code, rule.Settings.Points, reason));
            }
        }

        var prediction = model?.Predict(FeatureExtractor.Extract(transaction, history));
        if (prediction is not null && prediction.Probability >= options.Model.MinProbability)
        {
            signals.Add(new Signal(ModelSignalCode, options.Model.Points, string.Create(CultureInfo.InvariantCulture,
                $"Model probability {prediction.Probability:0.00}. Main factors: {string.Join(", ", prediction.TopFeatures)}.")));
        }

        var score = Math.Min(MaxScore, signals.Sum(s => s.Points));
        return new RiskAssessment(score, Decide(score), signals, prediction?.Probability, model?.Version);
    }

    private Decision Decide(int score) =>
        score >= options.DeclineThreshold ? Decision.Decline
        : score >= options.ReviewThreshold ? Decision.Review
        : Decision.Approve;
}
