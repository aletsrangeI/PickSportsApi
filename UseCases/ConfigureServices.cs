using System.Reflection;
using Common.Security;
using Interface.Security;
using Interface.UseCases;
using Interface.UseCases.Knockout;
using Microsoft.Extensions.DependencyInjection;
using UseCases.Auth;
using UseCases.Catalogos;
using UseCases.ContenidoCatalogos;
using UseCases.FormFields;
using UseCases.Picks;
using UseCases.Quinielas;
using UseCases.Security;
using UseCases.Users;
using Validator;
using Validator.Auth;
using Validator.Pick;
using Validator.Quiniela;

namespace UseCases;

public static class ConfigureServices
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        // Mapping (Riok.Mapperly - Zero reflection, high performance)
        services.AddSingleton<Interface.Mapping.IAppMapper, UseCases.Common.Mapping.AppMapper>();
        // Security & Transversal
        services.AddSingleton<PasswordHasher>();
        services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();
        services.AddScoped<IAvatarStorageService, AvatarStorageService>();

        // Application Use Cases
        services.AddScoped<IAuthApplication, AuthApplication>();
        services.AddScoped<ISeasonProvisioner, UseCases.Seasons.SeasonProvisioner>();
        services.AddScoped<ISeasonAdminApplication, UseCases.Seasons.SeasonAdminApplication>();
        services.AddScoped<IQuinielaApplication, QuinielaApplication>();
        services.AddScoped<IUsersApplication, UsersApplication>();
        services.AddScoped<IContenidoCatalogoApplication, ContenidoCatalogosApplication>();
        services.AddScoped<IFormFieldApplication, FormFieldApplication>();
        services.AddScoped<ICatalogosApplication, CatalogosApplication>();
        services.AddScoped<IPickApplication, PickApplication>();
        services.AddSingleton<UseCases.Scoring.ScoringEngine>();
        services.AddScoped<IScoringApplication, UseCases.Scoring.ScoringApplication>();
        services.AddScoped<IWhatsAppReportService, UseCases.Reports.WhatsAppReportService>();
        services.AddScoped<IBulletinApplication, UseCases.Bulletin.BulletinApplication>();
        services.AddSingleton<UseCases.Bulletin.LeagueDerbyDetector>();
        services.AddSingleton<UseCases.Bulletin.StreakCalculatorService>();
        services.AddScoped<IBulletinNarrativeService, UseCases.Bulletin.GeminiBulletinNarrativeService>();
        services.AddScoped<IWebPushNotificationService, UseCases.Notifications.WebPushNotificationService>();
        services.AddScoped<INotificationsApplication, UseCases.Notifications.NotificationsApplication>();
        services.AddScoped<IQuinielaReminderApplication, UseCases.Notifications.QuinielaReminderApplication>();
        services.AddScoped<IXlsxParserService, UseCases.Migration.ClosedXmlParserService>();
        services.AddScoped<IQuinielaMigrationService, UseCases.Migration.QuinielaMigrationService>();
        services.AddSingleton<UseCases.Broadcasters.BroadcastRuleEngine>();
        services.AddScoped<IBroadcastService, UseCases.Broadcasters.BroadcastService>();
        services.AddSingleton<UseCases.CustomEvents.CustomEventScoringEngine>();
        services.AddScoped<ICustomEventApplication, UseCases.CustomEvents.CustomEventApplication>();
        services.AddScoped<IKnockoutFormatStrategy, UseCases.Liguilla.Strategies.FmfLiguillaStrategy>();
        services.AddScoped<IKnockoutFormatStrategy, UseCases.Liguilla.Strategies.NhlBestOfSevenStrategy>();
        services.AddScoped<IKnockoutFormatStrategy, UseCases.Liguilla.Strategies.NflReseededStrategy>();
        services.AddScoped<IKnockoutFormatStrategy, UseCases.Liguilla.Strategies.UefaTwoLegStrategy>();
        services.AddScoped<IKnockoutStrategyResolver, UseCases.Liguilla.KnockoutStrategyResolver>();
        services.AddScoped<IEspnKnockoutParser, UseCases.Liguilla.Espn.EspnKnockoutParser>();
        services.AddScoped<IEspnKnockoutSyncService, UseCases.Liguilla.Espn.EspnKnockoutSyncService>();
        services.AddScoped<IKnockoutSimulationBuilder, UseCases.Liguilla.Simulation.NhlSimulationBuilder>();
        services.AddScoped<IKnockoutSimulationBuilder, UseCases.Liguilla.Simulation.NflSimulationBuilder>();
        services.AddScoped<IKnockoutSimulationBuilder, UseCases.Liguilla.Simulation.UefaSimulationBuilder>();
        services.AddScoped<IKnockoutSimulationBuilder, UseCases.Liguilla.Simulation.FmfSimulationBuilder>();
        services.AddScoped<IKnockoutSimulationService, UseCases.Liguilla.Simulation.KnockoutSimulationService>();
        services.AddScoped<ILiguillaApplication, UseCases.Liguilla.LiguillaApplication>();
        services.AddSingleton<UseCases.Challenges.ChallengeScoringEngine>();
        services.AddScoped<IChallengeApplication, UseCases.Challenges.ChallengeApplication>();
        services.AddSingleton<UseCases.Wrapped.SeasonWrappedEngine>();
        services.AddScoped<IWrappedApplication, UseCases.Wrapped.WrappedApplication>();
        services.AddScoped<IAchievementApplication, UseCases.Gamification.AchievementApplication>();
        services.AddScoped<IGamificationApplication, UseCases.Gamification.GamificationApplication>();
        services.AddScoped<IDuelApplication, UseCases.Duels.DuelApplication>();
        services.AddScoped<IChampionApplication, UseCases.Champions.ChampionApplication>();

        // Validators
        services.AddTransient<RegisterRequestDtoValidator>();
        services.AddTransient<LoginRequestDtoValidator>();
        services.AddTransient<ClaimAccountRequestDtoValidator>();
        services.AddTransient<CreateQuinielaDtoValidator>();
        services.AddTransient<JoinQuinielaDtoValidator>();
        services.AddTransient<SubmitPickDtoValidator>();
        services.AddTransient<UsersDTOValidator>();
        services.AddTransient<ContenidoCatalogosDTOValidator>();
        services.AddTransient<CatalogosDTOValidator>();
        services.AddTransient<FormFieldDTOValidator>();
        services.AddTransient<Validator.Notifications.PushSubscriptionRequestValidator>();

        return services;
    }
}