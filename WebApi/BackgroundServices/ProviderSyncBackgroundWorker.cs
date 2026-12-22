using Common;
using Interface.Providers;
using Microsoft.Extensions.Options;
using UseCases.Esports;

namespace WebApi.BackgroundServices;

/// <summary>
/// Sincroniza PandaScore en segundo plano (SPEC-028 §5): una llamada delta global por ciclo,
/// alta de series una vez al día y sondeo rápido mientras el delta trae partidos.
/// Patrón tomado de <c>EspnLiveScoreBackgroundWorker</c>.
/// </summary>
public class ProviderSyncBackgroundWorker : BackgroundService
{
    /// <summary>Espera tras un ciclo que trajo partidos (partidos en juego o recién terminados).</summary>
    private static readonly TimeSpan ActiveDelay = TimeSpan.FromSeconds(60);

    /// <summary>Espera de reposo: el presupuesto de PandaScore sobra con 12 ciclos por hora.</summary>
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMinutes(5);

    /// <summary>Espera tras un error de sincronización (el worker no se detiene).</summary>
    private static readonly TimeSpan ErrorDelay = TimeSpan.FromMinutes(5);

    /// <summary>Revisión de la configuración mientras el proveedor está deshabilitado.</summary>
    private static readonly TimeSpan DisabledCheckDelay = TimeSpan.FromMinutes(10);

    /// <summary>Cadencia del alta de series nuevas.</summary>
    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromHours(24);

    /// <summary>Retardo inicial para que la aplicación termine de arrancar.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(10);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptions<PandaScoreOptions> _options;
    private readonly IAppLogger<ProviderSyncBackgroundWorker> _logger;

    private DateTime _lastDiscoveryUtc = DateTime.MinValue;
    private bool _disabledWarningLogged;

    public ProviderSyncBackgroundWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<PandaScoreOptions> options,
        IAppLogger<ProviderSyncBackgroundWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("[PandaScoreWorker] Iniciando sincronización de esports.");

        await Task.Delay(StartupDelay, stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = await RunCycleAsync(stoppingToken);

            if (delay is null)
            {
                await Task.Delay(DisabledCheckDelay, stoppingToken);
                continue;
            }

            _logger.LogInformation(
                "[PandaScoreWorker] Próximo ciclo en {0:N0} segundos.", delay.Value.TotalSeconds);

            await Task.Delay(delay.Value, stoppingToken);
        }

        _logger.LogInformation("[PandaScoreWorker] Deteniendo la sincronización de esports.");
    }

    /// <summary>
    /// Ejecuta un ciclo completo. Devuelve la espera sugerida o <c>null</c> si el proveedor está
    /// deshabilitado (sin token o con <see cref="PandaScoreOptions.Enabled"/> en falso).
    /// Una excepción se registra y no mata al worker.
    /// </summary>
    public async Task<TimeSpan?> RunCycleAsync(CancellationToken ct = default)
    {
        var options = _options.Value;

        if (!options.Enabled || string.IsNullOrWhiteSpace(options.Token))
        {
            if (!_disabledWarningLogged)
            {
                _logger.LogWarning(
                    "[PandaScoreWorker] Sincronización deshabilitada (Enabled={0}); se revisa la configuración cada 10 minutos.",
                    options.Enabled);
                _disabledWarningLogged = true;
            }

            return null;
        }

        _disabledWarningLogged = false;

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var syncService = scope.ServiceProvider.GetRequiredService<IProviderSyncService>();

            var result = await syncService.SyncDeltaAsync(ct);

            // Alta de series nuevas al arrancar y después cada 24 horas (spec §5).
            if (DateTime.UtcNow - _lastDiscoveryUtc >= DiscoveryInterval)
            {
                var createdSeasons = await syncService.DiscoverNewSeriesAsync(ct);
                _lastDiscoveryUtc = DateTime.UtcNow;

                _logger.LogInformation(
                    "[PandaScoreWorker] Descubrimiento de series: {0} temporadas nuevas.", createdSeasons);
            }

            return result.MatchesProcessed > 0 ? ActiveDelay : IdleDelay;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError("[PandaScoreWorker] Error en el ciclo de sincronización: {0}", ex.Message);
            return ErrorDelay;
        }
    }
}
