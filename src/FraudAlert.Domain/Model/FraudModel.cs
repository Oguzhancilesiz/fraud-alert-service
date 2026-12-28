using System.Text.Json;

namespace FraudAlert.Domain.Model;

public sealed record ModelFeature(string Name, double Mean, double StdDev, double Weight);

public sealed record ModelPrediction(double Probability, IReadOnlyList<string> TopFeatures);

/// <summary>
/// Logistic regression stored as plain JSON. Deliberately simple: every weight can be read and diffed in a pull request,
/// and every prediction can be explained by the features that pushed it up.
/// </summary>
public sealed record FraudModel(string Version, double Bias, IReadOnlyList<ModelFeature> Features)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public ModelPrediction Predict(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count != Features.Count)
        {
            throw new ArgumentException($"Expected {Features.Count} features, got {values.Count}.", nameof(values));
        }

        var contributions = Features
            .Select((f, i) => (f.Name, Value: f.Weight * (values[i] - f.Mean) / f.StdDev))
            .ToList();
        var logit = Bias + contributions.Sum(c => c.Value);

        return new ModelPrediction(
            1 / (1 + Math.Exp(-logit)),
            [.. contributions.Where(c => c.Value > 0).OrderByDescending(c => c.Value).Take(3).Select(c => c.Name)]);
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Loads a model and refuses one that does not match the features this build computes.</summary>
    public static FraudModel FromJson(string json)
    {
        var model = JsonSerializer.Deserialize<FraudModel>(json, Json)
                    ?? throw new InvalidDataException("The model file is empty.");

        if (string.IsNullOrWhiteSpace(model.Version)
            || model.Features is null
            || !model.Features.Select(f => f.Name).SequenceEqual(FeatureExtractor.Names))
        {
            throw new InvalidDataException("The model does not match the features of this build. Train it again.");
        }

        if (!double.IsFinite(model.Bias)
            || model.Features.Any(f => !double.IsFinite(f.Weight) || !double.IsFinite(f.Mean) || !(f.StdDev > 0)))
        {
            throw new InvalidDataException("The model contains invalid numbers.");
        }

        return model;
    }
}
