using System.Net;
using FraudAlert.Infrastructure.Notifications;
using FraudAlert.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FraudAlert.IntegrationTests.Requests;

namespace FraudAlert.IntegrationTests;

public class OutboxTests(ServiceFixture service)
{
    private OutboxDispatcher Dispatcher => service.Services.GetRequiredService<OutboxDispatcher>();

    private async Task DispatchAllAsync()
    {
        while (await Dispatcher.DispatchNextAsync(Ct))
        {
        }
    }

    private Task<OutboxMessage> MessageForAsync(string alertId) => service.WithDatabaseAsync(db => db.Outbox
        .FromSql($"select * from outbox where payload ->> 'alertId' = {alertId}").AsNoTracking().SingleAsync(Ct));

    [Fact]
    public async Task An_alert_is_delivered_once_signed_and_without_personal_data()
    {
        service.Webhook.Answer = HttpStatusCode.OK;
        var customer = NewId("C");
        var alertId = (await service.ScoreFraudAsync(customer)).Text("alertId");
        await DispatchAllAsync();
        await DispatchAllAsync();

        var (headers, body) = Assert.Single(service.Webhook.Received, r => r.Body.Contains(alertId, StringComparison.Ordinal));
        Assert.Equal(OutboxDispatcher.Sign(WebhookReceiver.Secret, headers["X-Fraud-Timestamp"], body), headers["X-Fraud-Signature"]);
        Assert.DoesNotContain(customer, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_receiver_is_retried_later_then_given_up()
    {
        await DispatchAllAsync();
        service.Webhook.Answer = HttpStatusCode.InternalServerError;
        try
        {
            var alertId = (await service.ScoreFraudAsync()).Text("alertId");

            await DispatchAllAsync();
            var message = await MessageForAsync(alertId);
            Assert.Equal((1, "HTTP 500"), (message.Attempts, message.LastError));
            Assert.Equal(service.Clock.GetUtcNow().AddSeconds(2), message.NextAttemptAt);

            // The limit is three attempts in this configuration.
            for (var i = 0; i < 4; i++)
            {
                await service.WithDatabaseAsync(db => db.Outbox.Where(m => m.Id == message.Id).ExecuteUpdateAsync(
                    s => s.SetProperty(m => m.NextAttemptAt, service.Clock.GetUtcNow()), Ct));
                await DispatchAllAsync();
            }

            message = await MessageForAsync(alertId);
            Assert.Equal(3, message.Attempts);
            Assert.NotNull(message.AbandonedAt);
            Assert.Null(message.DeliveredAt);
        }
        finally
        {
            service.Webhook.Answer = HttpStatusCode.OK;
        }
    }

    [Fact]
    public void Waiting_time_doubles_up_to_an_hour()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), OutboxDispatcher.BackoffAfter(1));
        Assert.Equal(TimeSpan.FromSeconds(8), OutboxDispatcher.BackoffAfter(3));
        Assert.Equal(TimeSpan.FromHours(1), OutboxDispatcher.BackoffAfter(30));
    }
}
