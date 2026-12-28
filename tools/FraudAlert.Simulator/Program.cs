using System.Globalization;
using FraudAlert.Domain.Model;
using FraudAlert.Domain.Rules;
using FraudAlert.Domain.Scoring;
using FraudAlert.Simulator;

const int TrainingSeed = 1;
const int EvaluationSeed = 2;
const int DemoSeed = 3;

var fixedEnd = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

switch (args)
{
    case ["train", var modelPath, var reportPath]:
        Train(modelPath, reportPath);
        return 0;

    case ["run", var url]:
        return await RunAsync(new Uri(url.TrimEnd('/') + "/"));

    default:
        Console.Error.WriteLine("""
            Usage:
              train <model.json> <report.md>   Train on synthetic data and evaluate on data the model has not seen.
              run <service url>                Send a synthetic month to a running service.
                                               Needs SCORER_API_KEY and ANALYST_API_KEY in the environment.
            """);
        return 1;
}

void Train(string modelPath, string reportPath)
{
    var rules = RuleSet.Create(new RuleOptions());
    var rulesOnly = new FraudEngine(rules, new ScoringOptions());

    var training = new SyntheticBank(TrainingSeed, customers: 1_500, days: 90, fixedEnd).Generate();
    var samples = Replay.Run(training, rulesOnly)
        .Select(r => (FeatureExtractor.Extract(r.Event.Transaction, r.History), r.Event.IsFraud))
        .ToList();
    var model = ModelTrainer.Train(samples, "synthetic-lr-1");
    File.WriteAllText(modelPath, model.ToJson() + "\n");

    // Other customers, other amounts, other fraud: a different seed.
    var unseen = new SyntheticBank(EvaluationSeed, customers: 1_500, days: 90, fixedEnd).Generate();
    var withModel = new FraudEngine(rules, new ScoringOptions { Model = new ModelOptions { Enabled = true } }, model);

    var markdown = $"""
        # Evaluation on synthetic data

        Written by `dotnet run --project tools/FraudAlert.Simulator -- train ...`; do not edit by hand.

        The data is invented, and the fraud scenarios were written by the same person as the rules. These numbers show
        that the pieces work together. They say nothing about how the service would do on real transactions.

        Some fraud cannot be seen one transaction at a time. The tiny purchases that test a stolen card look like any
        other coffee, and the first payments into a mule account look like any other transfer. That is why the last
        column counts attacks: was at least one transaction of the attack flagged?

        {Evaluate(unseen, rulesOnly).ToMarkdown("Rules only")}
        {Evaluate(unseen, withModel).ToMarkdown("Rules and model")}
        """;
    File.WriteAllText(reportPath, markdown);
    Console.WriteLine(markdown);
}

static Report Evaluate(IReadOnlyList<SyntheticEvent> events, FraudEngine engine)
{
    var report = new Report();
    foreach (var r in Replay.Run(events, engine))
    {
        report.Add(r.Event, r.Assessment.Decision);
    }

    return report;
}

static async Task<int> RunAsync(Uri url)
{
    var scorerKey = Environment.GetEnvironmentVariable("SCORER_API_KEY");
    var analystKey = Environment.GetEnvironmentVariable("ANALYST_API_KEY");
    if (string.IsNullOrEmpty(scorerKey) || string.IsNullOrEmpty(analystKey))
    {
        Console.Error.WriteLine("Set SCORER_API_KEY and ANALYST_API_KEY.");
        return 1;
    }

    var events = new SyntheticBank(DemoSeed, customers: 100, days: 45, DateTimeOffset.UtcNow).Generate();
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Sending {events.Count:N0} synthetic transactions to {url} ..."));

    var (report, latencies) = await new ApiRunner(url, scorerKey, analystKey).RunAsync(events);
    var sorted = latencies.Order().ToList();

    Console.WriteLine();
    Console.WriteLine(report.ToMarkdown("Result"));
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"Response time, one request at a time: median {sorted[sorted.Count / 2]:0.0} ms, p95 {sorted[(int)(sorted.Count * 0.95)]:0.0} ms, p99 {sorted[(int)(sorted.Count * 0.99)]:0.0} ms"));
    return 0;
}
