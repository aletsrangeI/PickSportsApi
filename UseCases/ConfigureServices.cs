using System.Reflection;
using Common.Security;
using Interface.Providers;
using Interface.Security;
using Interface.UseCases;
using Interface.UseCases.Knockout;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using UseCases.Auth;
using UseCases.Catalogos;
using UseCases.ContenidoCatalogos;
using UseCases.Esports;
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
        services.AddScoped<IMemberRemovalApplication, MemberRemovalApplication>();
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
        // SPEC-030: puerta de politica de notificaciones; mismo ciclo de vida que QuinielaReminderApplication.
        services.AddScoped<INotificationDispatcher, UseCases.Notifications.NotificationDispatcher>();
        // SPEC-030: preferencias y bandeja del usuario autenticado (plan 2.7).
        services.AddScoped<INotificationPreferencesApplication, UseCases.Notifications.NotificationPreferencesApplication>();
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
        // SPEC-028 Fase 2: llaves de LoL resueltas por grafo (doble y simple eliminación).
        services.AddScoped<IKnockoutFormatStrategy, UseCases.Liguilla.Strategies.LolDoubleElimStrategy>();
        services.AddScoped<IKnockoutFormatStrategy, UseCases.Liguilla.Strategies.LolSingleElimStrategy>();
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

        // SPEC-032: cartas coleccionables. El motor es puro; el azar es criptográfico y se sustituye en pruebas.
        services.AddSingleton<UseCases.Cards.CardPackEngine>();
        services.AddSingleton<ICardRandom, UseCases.Cards.CryptoCardRandom>();
        services.AddScoped<ICardApplication, UseCases.Cards.CardApplication>();
        services.AddScoped<UseCases.Cards.CardInfoService>();
        services.AddScoped<ICardPlayApplication, UseCases.Cards.CardPlayApplication>();

        // SPEC-028: proveedor PandaScore (esports de League of Legends).
        // Las opciones se arman a mano porque esta capa no recibe IConfiguration.
        services.AddOptions();
        services.AddSingleton(sp => BuildPandaScoreOptions(sp.GetService<IConfiguration>()));
        services.AddSingleton<IOptions<PandaScoreOptions>>(sp => Options.Create(sp.GetRequiredService<PandaScoreOptions>()));
        services.AddHttpClient<IEsportsProviderClient, PandaScoreClient>((sp, client) =>
            client.BaseAddress = ResolvePandaScoreBaseAddress(sp.GetRequiredService<PandaScoreOptions>()));

        // Funciones puras de LoL (etapas, jornadas, llave y estados): sin estado, se comparten.
        services.AddSingleton<ILolStageClassifier, LolStageClassifier>();
        services.AddSingleton<ILolWeekBuilder, LolWeekBuilder>();
        services.AddSingleton<IBracketGraphBuilder, BracketGraphBuilder>();
        services.AddSingleton<IProviderStatusMapper, ProviderStatusMapper>();

        // SPEC-028 Fase 2: siembra los nodos oficiales de la llave de LoL desde el proveedor.
        services.AddScoped<ILolBracketNodeSync, UseCases.Esports.LolBracketNodeSync>();

        // Sincronización scoped, igual que IEspnSyncService.
        services.AddScoped<IProviderSyncService, ProviderSyncService>();
        // SPEC-035 (R8): estado de ESPN y PandaScore para el panel de administración.
        services.AddScoped<IProviderStatusApplication, UseCases.Providers.ProviderStatusApplication>();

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
        services.AddTransient<Validator.Notifications.UpdateNotificationPreferencesRequestValidator>();
        services.AddTransient<Validator.Notifications.SetQuinielaNotificationLevelRequestValidator>();

        return services;
    }

    /// <summary>
    /// Arma las opciones de PandaScore desde la sección <c>PandaScore</c> sin depender del binder de
    /// configuración. En local el token cae a la variable de entorno <c>PANDASCORE_TOKEN</c> (plan.md §6).
    /// </summary>
    private static PandaScoreOptions BuildPandaScoreOptions(IConfiguration? configuration)
    {
        var section = configuration?.GetSection(PandaScoreOptions.SectionName);
        var token = section?["Token"];
        var effectiveToken = string.IsNullOrWhiteSpace(token)
            ? Environment.GetEnvironmentVariable("PANDASCORE_TOKEN")
            : token;

        var options = new PandaScoreOptions
        {
            Enabled = bool.TryParse(section?["Enabled"], out var enabled) && enabled,
            Token = effectiveToken ?? string.Empty
        };

        var baseUrl = section?["BaseUrl"];
        if (!string.IsNullOrWhiteSpace(baseUrl)) options.BaseUrl = baseUrl;

        if (int.TryParse(section?["PerPage"], out var perPage) && perPage > 0) options.PerPage = perPage;

        // Ventana del descubrimiento diario (SPEC-028, ola 13): cualquier entero mayor o igual a 0 vale;
        // si el valor falta, no es numérico o es negativo se quedan los predeterminados de la clase.
        if (int.TryParse(section?["DiscoveryLookbackDays"], out var lookbackDays) && lookbackDays >= 0)
            options.DiscoveryLookbackDays = lookbackDays;

        if (int.TryParse(section?["DiscoveryLookaheadDays"], out var lookaheadDays) && lookaheadDays >= 0)
            options.DiscoveryLookaheadDays = lookaheadDays;

        return options;
    }

    /// <summary>Base del cliente HTTP de PandaScore, tomada de las propias opciones.</summary>
    private static Uri ResolvePandaScoreBaseAddress(PandaScoreOptions options)
    {
        return Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var baseAddress)
            ? baseAddress
            : new Uri("https://api.pandascore.co");
    }
}