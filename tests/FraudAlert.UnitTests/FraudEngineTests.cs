using System.ComponentModel.DataAnnotations;
using FraudAlert.Domain.Model;
using FraudAlert.Domain.Rules;
using FraudAlert.Domain.Scoring;
using FraudAlert.Domain.Transactions;

namespace FraudAlert.UnitTests;

public class FraudEngineTests
{
    private sealed record TestSettings : RuleSettings;

    private sealed class Always(string code, int points, bool enabled = true)
        : FraudRule<TestSettings>(code, "", new TestSettings { Points = points, Enabled = enabled })
    {
        public override string Check(Transaction transaction, CustomerHistory history) => "because";
    }

    private static RiskAssessment Assess(FraudModel? model, params IFraudRule[] rules) =>
        new FraudEngine(rules, new ScoringOptions(), model).Assess(Given.Transfer, Given.History);

    /// <summary>A model that always answers with (almost) the same probability.</summary>
    private static FraudModel ModelWithBias(double bias) =>
        new("test", bias, [.. FeatureExtractor.Names.Select(n => new ModelFeature(n, 0, 1, 0))]);

    [Theory]
    [InlineData(39, Decision.Approve)]
    [InlineData(40, Decision.Review)]
    [InlineData(79, Decision.Review)]
    [InlineData(80, Decision.Decline)]
    public void Decision_follows_the_thresholds(int points, Decision expected) =>
        Assert.Equal(expected, Assess(null, new Always("A", points)).Decision);

    [Fact]
    public void Points_add_up_and_stop_at_100()
    {
        Assert.Equal(50, Assess(null, new Always("A", 20), new Always("B", 30)).Score);
        Assert.Equal(100, Assess(null, new Always("A", 70), new Always("B", 70)).Score);
    }

    [Fact]
    public void Every_point_can_be_traced_to_a_reason()
    {
        var result = Assess(null, new Always("A", 20), new Always("B", 30));
        Assert.Equal([new Signal("A", 20, "because"), new Signal("B", 30, "because")], result.Signals);
    }

    [Fact]
    public void Disabled_rules_do_not_run() =>
        Assert.Empty(Assess(null, new Always("A", 100, enabled: false)).Signals);

    [Fact]
    public void A_confident_model_adds_a_signal()
    {
        var result = Assess(ModelWithBias(10), new Always("A", 20));
        Assert.Equal(45, result.Score);
        Assert.Contains(result.Signals, s => s.Code == FraudEngine.ModelSignalCode);
        Assert.Equal("test", result.ModelVersion);
    }

    [Fact]
    public void An_unsure_model_adds_nothing_but_its_probability_is_recorded()
    {
        var result = Assess(ModelWithBias(0));
        Assert.Empty(result.Signals);
        Assert.Equal(0.5, result.ModelProbability);
    }

    [Fact]
    public void The_model_alone_can_never_stop_a_payment() =>
        Assert.Equal(Decision.Approve, Assess(ModelWithBias(50)).Decision);

    [Theory]
    [InlineData(40, 80, 25, true)]
    [InlineData(80, 40, 25, false)] // thresholds swapped
    [InlineData(40, 80, 40, false)] // the model could decide on its own
    public void Options_that_break_the_guarantees_are_rejected(int review, int decline, int modelPoints, bool valid)
    {
        var options = new ScoringOptions
        {
            ReviewThreshold = review,
            DeclineThreshold = decline,
            Model = new ModelOptions { Points = modelPoints },
        };
        Assert.Equal(valid, Validator.TryValidateObject(options, new ValidationContext(options), null, true));
    }

    [Fact]
    public void Typical_account_takeover_is_declined()
    {
        var engine = new FraudEngine(RuleSet.Create(new RuleOptions()), new ScoringOptions());
        var result = engine.Assess(
            Given.Transfer with { Amount = 45_000 },
            Given.History with { IsKnownDevice = false, IsKnownBeneficiary = false, LocalHour = 3 });

        Assert.Equal(Decision.Decline, result.Decision);
        Assert.Equal(["AMOUNT_ANOMALY", "NEW_DEVICE", "NEW_BENEFICIARY", "UNUSUAL_HOUR"], result.Signals.Select(s => s.Code));
    }
}
