using FraudAlert.Domain.Model;
using FraudAlert.Domain.Rules;
using FraudAlert.Domain.Scoring;
using FraudAlert.Simulator;

namespace FraudAlert.UnitTests;

public class ModelTests
{
    private static FraudModel Shipped() => FraudModel.FromJson(File.ReadAllText("fraud-model.json"));

    [Fact]
    public void The_shipped_model_matches_this_build() =>
        Assert.Equal(FeatureExtractor.Names, Shipped().Features.Select(f => f.Name));

    [Fact]
    public void The_shipped_model_tells_an_ordinary_payment_from_a_takeover()
    {
        var model = Shipped();
        var ordinary = model.Predict(FeatureExtractor.Extract(Given.Transfer, Given.History));
        var takeover = model.Predict(FeatureExtractor.Extract(
            Given.Transfer with { Amount = 60_000 },
            Given.History with { IsKnownDevice = false, IsKnownBeneficiary = false, LocalHour = 3 }));

        Assert.InRange(ordinary.Probability, 0, 0.01);
        Assert.True(takeover.Probability > 20 * ordinary.Probability);
        Assert.Equal(3, takeover.TopFeatures.Count);
    }

    [Fact]
    public void Survives_a_round_trip()
    {
        var model = Shipped();
        Assert.Equal(model.ToJson(), FraudModel.FromJson(model.ToJson()).ToJson());
    }

    [Fact]
    public void A_model_for_other_features_is_refused()
    {
        var model = Shipped();
        var reordered = model with { Features = [.. model.Features.Reverse()] };
        Assert.Throws<InvalidDataException>(() => FraudModel.FromJson(reordered.ToJson()));
        Assert.Throws<InvalidDataException>(() => FraudModel.FromJson("{}"));
    }

    [Fact]
    public void Same_seed_same_data()
    {
        var a = new SyntheticBank(5, 30, 20, Given.Now).Generate();
        var b = new SyntheticBank(5, 30, 20, Given.Now).Generate();
        Assert.Equal(a, b);
    }

    /// <summary>Guards against a rule change that quietly ruins detection or floods the analysts.</summary>
    [Fact]
    public void Detection_quality_does_not_regress()
    {
        var engine = new FraudEngine(
            RuleSet.Create(new RuleOptions()),
            new ScoringOptions { Model = new ModelOptions { Enabled = true } },
            Shipped());
        var report = new Report();
        foreach (var r in Replay.Run(new SyntheticBank(11, 300, 90, Given.Now).Generate(), engine))
        {
            report.Add(r.Event, r.Assessment.Decision);
        }

        Assert.True(report.Recall > 0.6, $"Recall {report.Recall:0.00}");
        Assert.True(report.Precision > 0.6, $"Precision {report.Precision:0.00}");
        Assert.True(report.FalseAlarmRate < 0.005, $"False alarms {report.FalseAlarmRate:0.0000}");
    }
}
