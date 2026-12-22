using Common;
using Interface.Persistence;
using Interface.UseCases;

namespace WebApi.BackgroundServices;

/// <summary>
/// Worker en segundo plano de SPEC-030 (spec 3.6) que cada 5 minutos:
/// - Envía los resúmenes (digest) que corresponden vía INotificationDispatcher.FlushDigestsAsync.
/// - Una vez al día (la primera corrida pasada la medianoche UTC) aplica la retención de la
///   bandeja: borra los ítems con más de 30 días y guarda.
/// El worker nunca muere: cualquier excepción se registra y el ciclo continúa.
/// </summary>
public class NotificationDigestBackgroundWorker : BackgroundService
{
    /// <summary>Separación entre ciclos de envío de resúmenes (spec 3.6: cada 5 minutos).</summary>
    public static readonly TimeSpan CycleInterval = TimeSpan.FromMinutes(5);

    /// <summary>Días de retención de la bandeja in-app.</summary>
    private const int InboxRetentionDays = 30;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IAppLogger<NotificationDigestBackgroundWorker> _logger;

    /// <summary>Día UTC en que se ejecutó la retención por última vez (null = aún no corre).</summary>
    private DateTime? _lastRetentionDateUtc;

    public NotificationDigestBackgroundWorker(
        IServiceScopeFactory scopeFactory,
        IAppLogger<NotificationDigestBackgroundWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("[NotificationDigestWorker] Iniciando servicio en segundo plano de resúmenes de notificaciones.");

        // Retardo inicial de 20 segundos para permitir que la app y la BD completen su inicio
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var dispatcher = scope.ServiceProvider.GetRequiredService<INotificationDispatcher>();

                await RunCycleAsync(unitOfWork, dispatcher, DateTime.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError("[NotificationDigestWorker] Error en ciclo de resúmenes: {0}\n{1}", ex.Message, ex.StackTrace ?? "");
            }

            // Reposo de 5 minutos entre comprobaciones
            await Task.Delay(CycleInterval, stoppingToken);
        }

        _logger.LogInformation("[NotificationDigestWorker] Deteniendo servicio de resúmenes de notificaciones.");
    }

    /// <summary>
    /// Una iteración del worker: envía los resúmenes pendientes y, si es la primera corrida del
    /// día UTC, aplica la retención de la bandeja (30 días) con su Save. Público para probarlo
    /// directamente con Moq (mismo patrón que EspnLiveScoreBackgroundWorker.ProcessAutomationCycleAsync).
    /// Un fallo del flush o de la retención se registra y NO tumba el ciclo.
    /// </summary>
    public async Task RunCycleAsync(
        IUnitOfWork unitOfWork,
        INotificationDispatcher dispatcher,
        DateTime nowUtc,
        CancellationToken ct)
    {
        // 1. Resúmenes pendientes que cumplen la ventana de 90 min, la hora diaria o el fin del descanso.
        try
        {
            var usersWithDigest = await dispatcher.FlushDigestsAsync(nowUtc, ct);
            if (usersWithDigest > 0)
            {
                _logger.LogInformation("[NotificationDigestWorker] Se enviaron resúmenes a {0} usuarios.", usersWithDigest);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError("[NotificationDigestWorker] Error enviando resúmenes: {0}\n{1}", ex.Message, ex.StackTrace ?? "");
        }

        // 2. Retención diaria: solo la primera corrida de cada día UTC (la fecha se marca tras un
        // borrado exitoso, así un fallo se reintenta en el ciclo siguiente).
        if (_lastRetentionDateUtc == nowUtc.Date)
        {
            return;
        }

        try
        {
            var deleted = await unitOfWork.NotificationInbox.DeleteOlderThanAsync(nowUtc.AddDays(-InboxRetentionDays), ct);
            await unitOfWork.Save(ct);
            _lastRetentionDateUtc = nowUtc.Date;
            _logger.LogInformation("[NotificationDigestWorker] Retención de bandeja: {0} ítems con más de {1} días eliminados.", deleted, InboxRetentionDays);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError("[NotificationDigestWorker] Error aplicando la retención de bandeja: {0}\n{1}", ex.Message, ex.StackTrace ?? "");
        }
    }
}
