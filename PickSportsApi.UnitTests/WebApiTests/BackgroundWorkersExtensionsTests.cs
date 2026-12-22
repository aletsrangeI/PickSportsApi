using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WebApi.BackgroundServices;
using WebApi.Modules.Workers;
using Xunit;

namespace PickSportsApi.UnitTests.WebApiTests;

public class BackgroundWorkersExtensionsTests
{
    private static ServiceCollection Register(params (string Key, string Value)[] values)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value))
            .Build();

        var services = new ServiceCollection();
        services.AddBackgroundWorkers(config);
        return services;
    }

    private static bool HasWorker<T>(IServiceCollection services) =>
        services.Any(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(T));

    [Fact]
    public void AddBackgroundWorkers_KeysAbsent_RegistersAllWorkers()
    {
        // Producción no define las claves: conserva el comportamiento anterior.
        var services = Register();

        Assert.True(HasWorker<EspnLiveScoreBackgroundWorker>(services));
        Assert.True(HasWorker<QuinielaReminderBackgroundWorker>(services));
        Assert.True(HasWorker<ProviderSyncBackgroundWorker>(services));
        Assert.True(HasWorker<NotificationDigestBackgroundWorker>(services));
    }

    [Fact]
    public void AddBackgroundWorkers_AllTrue_RegistersAllWorkers()
    {
        var services = Register(
            (BackgroundWorkersExtensions.EspnLiveScoreKey, "true"),
            (BackgroundWorkersExtensions.QuinielaReminderKey, "true"),
            (BackgroundWorkersExtensions.ProviderSyncKey, "true"),
            (BackgroundWorkersExtensions.NotificationDigestKey, "true"));

        Assert.True(HasWorker<EspnLiveScoreBackgroundWorker>(services));
        Assert.True(HasWorker<QuinielaReminderBackgroundWorker>(services));
        Assert.True(HasWorker<ProviderSyncBackgroundWorker>(services));
        Assert.True(HasWorker<NotificationDigestBackgroundWorker>(services));
    }

    [Fact]
    public void AddBackgroundWorkers_AllFalse_RegistersNoWorker()
    {
        var services = Register(
            (BackgroundWorkersExtensions.EspnLiveScoreKey, "false"),
            (BackgroundWorkersExtensions.QuinielaReminderKey, "false"),
            (BackgroundWorkersExtensions.ProviderSyncKey, "false"),
            (BackgroundWorkersExtensions.NotificationDigestKey, "false"));

        Assert.False(HasWorker<EspnLiveScoreBackgroundWorker>(services));
        Assert.False(HasWorker<QuinielaReminderBackgroundWorker>(services));
        Assert.False(HasWorker<ProviderSyncBackgroundWorker>(services));
        Assert.False(HasWorker<NotificationDigestBackgroundWorker>(services));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void AddBackgroundWorkers_OnlyEspnEnabled_RegistersOnlyEspnWorker()
    {
        var services = Register(
            (BackgroundWorkersExtensions.EspnLiveScoreKey, "true"),
            (BackgroundWorkersExtensions.QuinielaReminderKey, "false"),
            (BackgroundWorkersExtensions.ProviderSyncKey, "false"),
            (BackgroundWorkersExtensions.NotificationDigestKey, "false"));

        Assert.True(HasWorker<EspnLiveScoreBackgroundWorker>(services));
        Assert.False(HasWorker<QuinielaReminderBackgroundWorker>(services));
        Assert.False(HasWorker<ProviderSyncBackgroundWorker>(services));
        Assert.False(HasWorker<NotificationDigestBackgroundWorker>(services));
    }

    [Fact]
    public void AddBackgroundWorkers_OnlyOneKeyDisabled_KeepsTheOthersOnByDefault()
    {
        var services = Register((BackgroundWorkersExtensions.QuinielaReminderKey, "false"));

        Assert.True(HasWorker<EspnLiveScoreBackgroundWorker>(services));
        Assert.False(HasWorker<QuinielaReminderBackgroundWorker>(services));
        Assert.True(HasWorker<ProviderSyncBackgroundWorker>(services));
        Assert.True(HasWorker<NotificationDigestBackgroundWorker>(services));
    }

    [Fact]
    public void AddBackgroundWorkers_ProviderSyncKeyAbsent_RegistersProviderSyncWorker()
    {
        var services = Register(
            (BackgroundWorkersExtensions.EspnLiveScoreKey, "false"),
            (BackgroundWorkersExtensions.QuinielaReminderKey, "false"));

        Assert.False(HasWorker<EspnLiveScoreBackgroundWorker>(services));
        Assert.False(HasWorker<QuinielaReminderBackgroundWorker>(services));
        Assert.True(HasWorker<ProviderSyncBackgroundWorker>(services));
        Assert.True(HasWorker<NotificationDigestBackgroundWorker>(services));
    }

    [Fact]
    public void AddBackgroundWorkers_ProviderSyncFalse_DoesNotRegisterProviderSyncAndKeepsOtherTwo()
    {
        var services = Register((BackgroundWorkersExtensions.ProviderSyncKey, "false"));

        Assert.True(HasWorker<EspnLiveScoreBackgroundWorker>(services));
        Assert.True(HasWorker<QuinielaReminderBackgroundWorker>(services));
        Assert.False(HasWorker<ProviderSyncBackgroundWorker>(services));
        Assert.True(HasWorker<NotificationDigestBackgroundWorker>(services));
    }

    [Theory]
    [InlineData("no")]
    [InlineData("0")]
    [InlineData("off")]
    [InlineData("quizas")]
    public void AddBackgroundWorkers_UnparseableValue_TurnsWorkerOffInsteadOfFailingOpen(string value)
    {
        // Un valor presente que no se puede interpretar nunca debe dejar un worker corriendo contra datos reales.
        var services = Register((BackgroundWorkersExtensions.EspnLiveScoreKey, value));

        Assert.False(HasWorker<EspnLiveScoreBackgroundWorker>(services));
        Assert.True(HasWorker<QuinielaReminderBackgroundWorker>(services)); // las otras claves siguen ausentes = encendidas
        Assert.True(HasWorker<ProviderSyncBackgroundWorker>(services));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AddBackgroundWorkers_BlankValue_IsTreatedAsAbsent(string value)
    {
        var services = Register((BackgroundWorkersExtensions.EspnLiveScoreKey, value));

        Assert.True(HasWorker<EspnLiveScoreBackgroundWorker>(services));
    }

    [Fact]
    public void AddBackgroundWorkers_NotificationDigestKeyAbsent_RegistersDigestWorker()
    {
        // SPEC-030: clave ausente = encendido, con la misma semántica que el resto de los workers.
        var services = Register(
            (BackgroundWorkersExtensions.EspnLiveScoreKey, "false"),
            (BackgroundWorkersExtensions.QuinielaReminderKey, "false"),
            (BackgroundWorkersExtensions.ProviderSyncKey, "false"));

        Assert.True(HasWorker<NotificationDigestBackgroundWorker>(services));
        Assert.False(HasWorker<EspnLiveScoreBackgroundWorker>(services));
        Assert.False(HasWorker<QuinielaReminderBackgroundWorker>(services));
        Assert.False(HasWorker<ProviderSyncBackgroundWorker>(services));
    }

    [Fact]
    public void AddBackgroundWorkers_NotificationDigestFalse_DoesNotRegisterDigestWorker()
    {
        var services = Register((BackgroundWorkersExtensions.NotificationDigestKey, "false"));

        Assert.False(HasWorker<NotificationDigestBackgroundWorker>(services));
        Assert.True(HasWorker<EspnLiveScoreBackgroundWorker>(services));
        Assert.True(HasWorker<QuinielaReminderBackgroundWorker>(services));
        Assert.True(HasWorker<ProviderSyncBackgroundWorker>(services));
    }

    [Theory]
    [InlineData("no")]
    [InlineData("0")]
    [InlineData("off")]
    [InlineData("quizas")]
    public void AddBackgroundWorkers_DigestUnparseableValue_TurnsDigestWorkerOffInsteadOfFailingOpen(string value)
    {
        // Un valor presente que no se puede interpretar nunca debe dejar un worker corriendo contra datos reales.
        var services = Register((BackgroundWorkersExtensions.NotificationDigestKey, value));

        Assert.False(HasWorker<NotificationDigestBackgroundWorker>(services));
        Assert.True(HasWorker<EspnLiveScoreBackgroundWorker>(services));
        Assert.True(HasWorker<QuinielaReminderBackgroundWorker>(services));
        Assert.True(HasWorker<ProviderSyncBackgroundWorker>(services));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AddBackgroundWorkers_DigestBlankValue_IsTreatedAsAbsent(string value)
    {
        var services = Register((BackgroundWorkersExtensions.NotificationDigestKey, value));

        Assert.True(HasWorker<NotificationDigestBackgroundWorker>(services));
    }
}
