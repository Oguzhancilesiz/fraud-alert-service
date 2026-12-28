using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FraudAlert.Domain.Alerts;
using FraudAlert.Domain.Scoring;
using FraudAlert.Domain.Transactions;
using FraudAlert.Infrastructure.Notifications;
using FraudAlert.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FraudAlert.Infrastructure;

/// <summary>Scores a transaction exactly once and stores decision, alert and notification atomically.</summary>
public sealed partial class ScoringService(
    FraudDbContext db,
    HistoryReader historyReader,
    FraudEngine engine,
    TimeProvider clock,
    ILogger<ScoringService> logger)
{
    public const string MeterName = "FraudAlert";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> Decisions = Meter.CreateCounter<long>("fraud.decisions");
    private static readonly Counter<long> SignalsFired = Meter.CreateCounter<long>("fraud.signals");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("fraud.scoring.duration", "ms");

    public async Task<ScoreResult> ScoreAsync(Transaction transaction, string? beneficiaryMasked, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        var started = Stopwatch.GetTimestamp();
        var requestHash = HashOf(transaction);

        await using var dbTransaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Two payments of one customer arriving together must see each other, or both slip under the velocity
            // limit. The lock is per customer, so different customers never wait for one another.
            await db.Database.ExecuteSqlAsync($"set local lock_timeout = '2s'", ct);
            await db.Database.ExecuteSqlAsync(
                $"select pg_advisory_xact_lock(hashtextextended({transaction.CustomerId}, 0))", ct);

            if (await FindExistingAsync(transaction.Id, requestHash, ct) is { } existing)
            {
                return existing;
            }

            var history = await historyReader.ReadAsync(transaction, ct);
            var assessment = engine.Assess(transaction, history);
            var now = clock.GetUtcNow();
            var record = ToRecord(transaction, beneficiaryMasked, requestHash, assessment, now);
            db.Transactions.Add(record);

            Alert? alert = null;
            if (assessment.Decision != Decision.Approve)
            {
                alert = Alert.Raise(record.Id, assessment, now);
                db.Alerts.Add(alert);
                db.Outbox.Add(AlertNotification.Create(alert, record));
            }

            await db.SaveChangesAsync(ct);
            await dbTransaction.CommitAsync(ct);

            Measure(assessment, started);
            LogScored(transaction.Id, assessment.Decision, assessment.Score);
            return new ScoreResult.Scored(record, alert?.Id, IsReplay: false);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return new ScoreResult.Busy();
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Same id sent for two different customers at the same moment: the customer lock cannot see that,
            // the unique index can.
            await dbTransaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return await FindExistingAsync(transaction.Id, requestHash, ct)
                   ?? throw new InvalidOperationException("Unique violation without a stored transaction.", e);
        }
    }

    private async Task<ScoreResult?> FindExistingAsync(string externalId, string requestHash, CancellationToken ct)
    {
        var existing = await db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.ExternalId == externalId, ct);
        if (existing is null)
        {
            return null;
        }

        if (existing.RequestHash != requestHash)
        {
            return new ScoreResult.IdReused();
        }

        var alertId = await db.Alerts
            .Where(a => a.TransactionId == existing.Id)
            .Select(a => (Guid?)a.Id)
            .SingleOrDefaultAsync(ct);
        return new ScoreResult.Scored(existing, alertId, IsReplay: true);
    }

    private static ScoredTransaction ToRecord(
        Transaction t, string? beneficiaryMasked, string requestHash, RiskAssessment assessment, DateTimeOffset now) => new()
        {
            Id = Guid.CreateVersion7(now),
            ExternalId = t.Id,
            RequestHash = requestHash,
            CustomerId = t.CustomerId,
            Type = t.Type,
            Channel = t.Channel,
            Amount = t.Amount,
            OccurredAt = t.OccurredAt.ToUniversalTime(),
            DeviceId = t.DeviceId,
            BeneficiaryHash = t.BeneficiaryHash,
            BeneficiaryMasked = beneficiaryMasked,
            MerchantCategoryCode = t.MerchantCategoryCode,
            Latitude = t.Location?.Latitude,
            Longitude = t.Location?.Longitude,
            ScoredAt = now,
            Score = assessment.Score,
            Decision = assessment.Decision,
            Signals = assessment.Signals,
            ModelProbability = assessment.ModelProbability,
            ModelVersion = assessment.ModelVersion,
            IsTrusted = assessment.Decision == Decision.Approve,
        };

    private static string HashOf(Transaction t)
    {
        // Normalised first, so "100" and "100.00", or two spellings of the same instant, count as the same request.
        var normalised = t with
        {
            Amount = decimal.Parse(t.Amount.ToString("0.00", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
            OccurredAt = t.OccurredAt.ToUniversalTime(),
        };
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalised))));
    }

    private static void Measure(RiskAssessment assessment, long started)
    {
        Decisions.Add(1, new KeyValuePair<string, object?>("decision", assessment.Decision.ToString()));
        foreach (var signal in assessment.Signals)
        {
            SignalsFired.Add(1, new KeyValuePair<string, object?>("code", signal.Code));
        }

        Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    // No customer, device or account in the logs: the transaction id is enough to find the rest.
    [LoggerMessage(LogLevel.Information, "Transaction {TransactionId} scored: {Decision} ({Score})")]
    private partial void LogScored(string transactionId, Decision decision, int score);
}
