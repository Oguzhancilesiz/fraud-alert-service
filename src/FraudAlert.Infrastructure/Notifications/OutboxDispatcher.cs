using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FraudAlert.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FraudAlert.Infrastructure.Notifications;

/// <summary>
/// Delivers outbox messages at least once. Receivers drop duplicates by the <c>X-Fraud-Event-Id</c> header.
/// Several instances can run side by side: <c>for update skip locked</c> hands each message to one of them.
/// </summary>
public sealed partial class OutboxDispatcher(
    IServiceScopeFactory scopes,
    IHttpClientFactory httpClients,
    IOptions<WebhookOptions> options,
    TimeProvider clock,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    public const string HttpClientName = "alert-webhook";
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.IsEnabled)
        {
            LogDisabled();
            return;
        }

        using var timer = new PeriodicTimer(options.Value.PollInterval, clock);
        do
        {
            try
            {
                while (await DispatchNextAsync(stoppingToken))
                {
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogFailed(e);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Handles one due message. Returns false when nothing is due.</summary>
    public async Task<bool> DispatchNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FraudDbContext>();
        await using var dbTransaction = await db.Database.BeginTransactionAsync(ct);

        var now = clock.GetUtcNow();
        var message = await db.Outbox.FromSql($"""
            select * from outbox
            where delivered_at is null and abandoned_at is null and next_attempt_at <= {now}
            order by next_attempt_at
            limit 1
            for update skip locked
            """).SingleOrDefaultAsync(ct);
        if (message is null)
        {
            return false;
        }

        message.Attempts++;
        var error = await TrySendAsync(message, now, ct);
        if (error is null)
        {
            message.DeliveredAt = now;
            message.LastError = null;
        }
        else
        {
            message.LastError = error;
            message.NextAttemptAt = now + BackoffAfter(message.Attempts);
            if (message.Attempts >= options.Value.MaxAttempts)
            {
                message.AbandonedAt = now;
                LogAbandoned(message.Id, message.Attempts, error);
            }
        }

        await db.SaveChangesAsync(ct);
        await dbTransaction.CommitAsync(ct);
        return true;
    }

    /// <summary>2 s, 4 s, 8 s ... capped at one hour.</summary>
    public static TimeSpan BackoffAfter(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(MaxBackoff.TotalSeconds, Math.Pow(2, attempts)));

    /// <summary>The timestamp is signed too, so a receiver can refuse a captured message that is replayed later.</summary>
    public static string Sign(string secret, string timestamp, string body) =>
        "sha256=" + Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{body}")));

    private async Task<string?> TrySendAsync(OutboxMessage message, DateTimeOffset now, CancellationToken ct)
    {
        var timestamp = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using var request = new HttpRequestMessage(HttpMethod.Post, options.Value.Url)
        {
            Content = new StringContent(message.Payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Fraud-Event", message.Type);
        request.Headers.Add("X-Fraud-Event-Id", message.Id.ToString());
        request.Headers.Add("X-Fraud-Timestamp", timestamp);
        request.Headers.Add("X-Fraud-Signature", Sign(options.Value.Secret!, timestamp, message.Payload));

        try
        {
            using var client = httpClients.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, ct);
            return response.IsSuccessStatusCode ? null : $"HTTP {(int)response.StatusCode}";
        }
        catch (HttpRequestException e)
        {
            return $"Connection failed: {e.HttpRequestError}";
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return "Timed out";
        }
    }

    [LoggerMessage(LogLevel.Information, "Webhook:Url is not set; alerts stay in the outbox.")]
    private partial void LogDisabled();

    [LoggerMessage(LogLevel.Error, "Outbox dispatch failed; trying again.")]
    private partial void LogFailed(Exception e);

    [LoggerMessage(LogLevel.Error, "Alert message {MessageId} abandoned after {Attempts} attempts: {Error}")]
    private partial void LogAbandoned(Guid messageId, int attempts, string error);
}
