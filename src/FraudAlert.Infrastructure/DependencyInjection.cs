using FraudAlert.Domain.Model;
using FraudAlert.Domain.Rules;
using FraudAlert.Domain.Scoring;
using FraudAlert.Infrastructure.Notifications;
using FraudAlert.Infrastructure.Persistence;
using FraudAlert.Infrastructure.Privacy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FraudAlert.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddFraudAlert(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // A wrong threshold must stop the deployment, not quietly approve fraud.
        services.AddOptions<ScoringOptions>().BindConfiguration(ScoringOptions.Section)
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<PrivacyOptions>().BindConfiguration(PrivacyOptions.Section)
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<WebhookOptions>().BindConfiguration(WebhookOptions.Section)
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<RuleOptions>().BindConfiguration(RuleOptions.Section)
            .Validate(
                o => RuleSet.Create(o).All(r => r.Settings.Points is >= 1 and <= 100),
                "Points of every rule must be between 1 and 100.")
            .ValidateOnStart();

        services.AddDbContext<FraudDbContext>(o => o
            .UseNpgsql(configuration.GetConnectionString("Database"))
            .UseSnakeCaseNamingConvention());

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<AccountHasher>();
        services.AddSingleton(sp =>
        {
            var scoring = sp.GetRequiredService<IOptions<ScoringOptions>>().Value;
            var rules = RuleSet.Create(sp.GetRequiredService<IOptions<RuleOptions>>().Value);
            var model = scoring.Model.Enabled
                ? FraudModel.FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, scoring.Model.Path)))
                : null;
            return new FraudEngine(rules, scoring, model);
        });
        services.AddScoped<HistoryReader>();
        services.AddScoped<ScoringService>();

        services.AddHttpClient(OutboxDispatcher.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10))
            // Following a redirect could carry the alert to an address nobody configured.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<OutboxDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxDispatcher>());

        return services;
    }
}
