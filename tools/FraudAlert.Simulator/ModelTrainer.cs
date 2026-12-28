using FraudAlert.Domain.Model;
using Microsoft.ML;
using Microsoft.ML.Calibrators;
using Microsoft.ML.Data;
using Microsoft.ML.Trainers;

namespace FraudAlert.Simulator;

/// <summary>
/// Trains a logistic regression with ML.NET, then keeps only its weights. The service needs no ML runtime, and the
/// model is a small JSON file people can read.
/// </summary>
public static class ModelTrainer
{
    private sealed class Row
    {
        public bool Label { get; init; }

        [VectorType(11)]
        public float[] Features { get; init; } = [];
    }

    public static FraudModel Train(IReadOnlyList<(double[] Features, bool IsFraud)> samples, string version)
    {
        ArgumentNullException.ThrowIfNull(samples);

        var columns = FeatureExtractor.Names.Count;
        var means = new double[columns];
        var deviations = new double[columns];
        for (var i = 0; i < columns; i++)
        {
            means[i] = samples.Average(s => s.Features[i]);
            var deviation = Math.Sqrt(samples.Average(s => Math.Pow(s.Features[i] - means[i], 2)));
            deviations[i] = deviation > 1e-9 ? deviation : 1;
        }

        var ml = new MLContext(seed: 1);
        var data = ml.Data.LoadFromEnumerable(samples.Select(s => new Row
        {
            Label = s.IsFraud,
            Features = [.. s.Features.Select((v, i) => (float)((v - means[i]) / deviations[i]))],
        }));
        var trainer = ml.BinaryClassification.Trainers.LbfgsLogisticRegression(
            new LbfgsLogisticRegressionBinaryTrainer.Options { L1Regularization = 0, L2Regularization = 1, NumberOfThreads = 1 });
        CalibratedModelParametersBase<LinearBinaryModelParameters, PlattCalibrator> trained = trainer.Fit(data).Model;

        return new FraudModel(
            version,
            Math.Round(trained.SubModel.Bias, 6),
            [.. FeatureExtractor.Names.Select((name, i) => new ModelFeature(
                name, Math.Round(means[i], 6), Math.Round(deviations[i], 6), Math.Round(trained.SubModel.Weights[i], 6)))]);
    }
}
