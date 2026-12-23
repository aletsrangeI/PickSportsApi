using System.Runtime.CompilerServices;
using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Notifications;
using Interface.Persistence;
using Interface.UseCases;
using Interface.UseCases.Knockout;
using UseCases.Scoring;

// SPEC-035: las pruebas del worker asignan el tope de eliminatorias (KnockoutSyncTimeout) para simular un ESPN lento.
[assembly: InternalsVisibleTo("PickSportsApi.UnitTests")]

namespace WebApi.BackgroundServices;

/// <summary>
/// Worker en segundo plano para automatización del ciclo de vida de los partidos:
/// - Monitorea partidos en vivo desde ESPN con sondeo adaptativo (2 min activo / 15 min idle). Solo sondea en vivo
///   las ligas con quinielas activas; el mantenimiento de cada jornada se intenta como máximo cada 6 h (24 h sin
///   quinielas) y, si ESPN falla, se reintenta a los 30 min (SPEC-035).
/// - Transición PUBLISHED -> LOCKED al arrancar el primer partido + Autollenado automático.
/// - Calificación inmediata y despacho de notificaciones Push (acierto vs fallo) al terminar cada partido.
/// - Transición LOCKED -> SCORED y asignación de galardones al concluir todos los partidos de la jornada.
/// </summary>
public class EspnLiveScoreBackgroundWorker : BackgroundService
{
    /// <summary>
    /// Separación mínima entre intentos de sincronizar las eliminatorias de una misma liga cuando hay un cruce sin
    /// resolver que ya empezó o empieza en menos de <see cref="KnockoutLookahead"/> (SPEC-035 R6).
    /// </summary>
    public static readonly TimeSpan KnockoutSyncInterval = TimeSpan.FromMinutes(30);

    /// <summary>Separación entre intentos de eliminatorias cuando no hay cruces próximos (SPEC-035 R6).</summary>
    public static readonly TimeSpan KnockoutIdleSyncInterval = TimeSpan.FromHours(6);

    /// <summary>Horizonte para considerar un cruce "próximo" y usar <see cref="KnockoutSyncInterval"/> (SPEC-035 R6).</summary>
    public static readonly TimeSpan KnockoutLookahead = TimeSpan.FromHours(48);

    /// <summary>
    /// Un cruce sin resolver cuya hora de inicio es anterior a ahora − 21 días ya no cuenta como próximo (SPEC-035 R6):
    /// 21 días cubren una serie al mejor de 7. El límite exacto sigue vigente.
    /// </summary>
    public static readonly TimeSpan KnockoutStaleAfter = TimeSpan.FromDays(21);

    /// <summary>Mantenimiento de una jornada de una liga con quinielas activas: como máximo un intento cada 6 h (SPEC-035 R4).</summary>
    public static readonly TimeSpan WeekMaintenanceInterval = TimeSpan.FromHours(6);

    /// <summary>Mantenimiento de una jornada de una liga sin quinielas activas: un intento cada 24 h (SPEC-035 R7).</summary>
    public static readonly TimeSpan WeekIdleMaintenanceInterval = TimeSpan.FromHours(24);

    /// <summary>Reintento tras un fallo de ESPN al sincronizar una jornada o unas eliminatorias (SPEC-035 R4).</summary>
    public static readonly TimeSpan WeekSyncRetryInterval = TimeSpan.FromMinutes(30);

    /// <summary>Tope de espera por liga para que un ESPN lento no retrase los marcadores en vivo (SPEC-035 R6).</summary>
    internal TimeSpan KnockoutSyncTimeout { get; set; } = TimeSpan.FromMinutes(2);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IAppLogger<EspnLiveScoreBackgroundWorker> _logger;
    private readonly object _knockoutSyncLock = new();
    private readonly Dictionary<int, DateTime> _lastKnockoutSyncAttemptUtc = new();
    private readonly object _weekSyncLock = new();
    private readonly Dictionary<int, DateTime> _nextWeekSyncAttemptUtc = new();
    private readonly TimeProvider _timeProvider;

    public TimeSpan NextSuggestedDelay { get; internal set; } = TimeSpan.FromMinutes(15);

    public EspnLiveScoreBackgroundWorker(
        IServiceScopeFactory scopeFactory,
        IAppLogger<EspnLiveScoreBackgroundWorker> logger,
        TimeProvider? timeProvider = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("[EspnLiveWorker] Iniciando servicio en segundo plano de monitoreo y Web Push.");

        // Pequeño retardo inicial para asegurar que la app y BD hayan completado su arranque
        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var hasActiveLiveMatches = false;

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var espnSync = scope.ServiceProvider.GetRequiredService<IEspnSyncService>();
                var dispatcher = scope.ServiceProvider.GetRequiredService<INotificationDispatcher>();
                var scoringApp = scope.ServiceProvider.GetRequiredService<IScoringApplication>();

                var bulletinApp = scope.ServiceProvider.GetService<IBulletinApplication>();

                hasActiveLiveMatches = await ProcessAutomationCycleAsync(unitOfWork, espnSync, dispatcher, scoringApp, stoppingToken, bulletinApp);

                try
                {
                    await AnnounceMissingPodiumsAsync(unitOfWork, dispatcher, bulletinApp, DateTime.UtcNow, stoppingToken, scoringApp);
                }
                catch (Exception podiumEx) when (podiumEx is not OperationCanceledException)
                {
                    _logger.LogWarning("[EspnLiveWorker] Falló el anuncio de podios pendientes: {0}", podiumEx.Message);
                }

                await SyncKnockoutLeaguesAsync(scope.ServiceProvider, unitOfWork, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError("[EspnLiveWorker] Error durante el ciclo de automatización: {0}\n{1}", ex.Message, ex.StackTrace ?? "");
            }

            var nextDelay = hasActiveLiveMatches ? TimeSpan.FromMinutes(2) : NextSuggestedDelay;
            _logger.LogInformation("[EspnLiveWorker] Ciclo finalizado. Próximo sondeo en {0:N1} minutos.", nextDelay.TotalMinutes);

            await Task.Delay(nextDelay, stoppingToken);
        }

        _logger.LogInformation("[EspnLiveWorker] Deteniendo servicio de automatización.");
    }

    /// <summary>
    /// SPEC-027: sincroniza las eliminatorias (Pick'em) de cada liga con formato de eliminatoria. SPEC-035 R6: cada
    /// <see cref="KnockoutSyncInterval"/> (30 min) si hay un cruce sin resolver que empieza en menos de 48 h, si no cada
    /// <see cref="KnockoutIdleSyncInterval"/> (6 h); las ligas sin quinielas activas se omiten. El intento cuenta aunque falle. Se ejecuta después de los
    /// marcadores en vivo y cada liga tiene un tope de <see cref="KnockoutSyncTimeout"/>, así que un ESPN lento no
    /// retrasa el ciclo en vivo. Un fallo se registra y no interrumpe el ciclo del worker.
    /// </summary>
    public async Task SyncKnockoutLeaguesAsync(IServiceProvider services, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        try
        {
            var knockoutSync = services.GetRequiredService<IEspnKnockoutSyncService>();
            var leagues = (await unitOfWork.Leagues.GetAllAsync())
                .Where(l => l.UsesEspn && !string.IsNullOrEmpty(l.KnockoutFormatCode))
                .ToList();

            var quinielaCache = new Dictionary<int, bool>();
            foreach (var league in leagues)
            {
                try
                {
                    var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;

                    // Sin tocar la base: nunca más de un intento cada KnockoutSyncInterval por liga (el intento cuenta aunque falle).
                    if (WasKnockoutAttemptWithin(league.Id, nowUtc, KnockoutSyncInterval)) continue;
                    if (!await HasActiveQuinielasAsync(league.Id, unitOfWork, quinielaCache)) continue;

                    var interval = await GetKnockoutSyncIntervalAsync(league, unitOfWork, nowUtc, ct);
                    if (WasKnockoutAttemptWithin(league.Id, nowUtc, interval)) continue;
                    RecordKnockoutAttempt(league.Id, nowUtc);

                    var changedNodes = await SyncKnockoutLeagueWithTimeoutAsync(knockoutSync, league, ct);
                    if (changedNodes > 0)
                        _logger.LogInformation("[EspnLiveWorker] Eliminatorias de '{0}': {1} nodos actualizados.", league.Name, changedNodes);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError("[EspnLiveWorker] Error sincronizando eliminatorias de '{0}': {1}\n{2}", league.Name, ex.Message, ex.StackTrace ?? "");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError("[EspnLiveWorker] Error sincronizando eliminatorias: {0}\n{1}", ex.Message, ex.StackTrace ?? "");
        }
    }

    /// <summary>
    /// Sincroniza las eliminatorias de una liga con el tope <see cref="KnockoutSyncTimeout"/>. Si el tope vence (y el
    /// apagado no), registra un fallo en EspnHealthLogs (SPEC-035 R6) y devuelve 0. Un apagado se propaga sin registrar nada.
    /// </summary>
    private async Task<int> SyncKnockoutLeagueWithTimeoutAsync(IEspnKnockoutSyncService knockoutSync, League league, CancellationToken ct)
    {
        using var leagueCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        leagueCts.CancelAfter(KnockoutSyncTimeout);

        try
        {
            return await knockoutSync.SyncLeagueAsync(league.Id, leagueCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && leagueCts.IsCancellationRequested)
        {
            _logger.LogWarning("[EspnLiveWorker] Tiempo agotado sincronizando eliminatorias de '{0}'.", league.Name);
            await RegisterKnockoutTimeoutAsync(league);
            return 0;
        }
    }

    /// <summary>
    /// Registra el tope vencido en EspnHealthLogs desde un scope propio: el scope del ciclo puede tener cambios a medias.
    /// Un fallo al registrarlo solo se anota en el log.
    /// </summary>
    private async Task RegisterKnockoutTimeoutAsync(League league)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await unitOfWork.EspnHealthLogs.InsertAsync(new EspnHealthLog
            {
                EndpointTested = $"eliminatorias:{league.Code}",
                HttpStatusCode = 0,
                IsSuccess      = false,
                ErrorMessage   = "Tiempo agotado al sincronizar eliminatorias",
                LatencyMs      = (int)KnockoutSyncTimeout.TotalMilliseconds,
                CheckedAt      = DateTime.UtcNow,
                Active         = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[EspnLiveWorker] No se pudo registrar el tope de eliminatorias: {0}", ex.Message);
        }
    }

    /// <summary>True si la liga tuvo un intento de eliminatorias hace menos de <paramref name="window"/>.</summary>
    private bool WasKnockoutAttemptWithin(int leagueId, DateTime nowUtc, TimeSpan window)
    {
        lock (_knockoutSyncLock)
        {
            return _lastKnockoutSyncAttemptUtc.TryGetValue(leagueId, out var lastAttemptUtc)
                && nowUtc - lastAttemptUtc < window;
        }
    }

    /// <summary>Registra el intento de eliminatorias de la liga (cuenta aunque falle).</summary>
    private void RecordKnockoutAttempt(int leagueId, DateTime nowUtc)
    {
        lock (_knockoutSyncLock)
        {
            _lastKnockoutSyncAttemptUtc[leagueId] = nowUtc;
        }
    }

    /// <summary>
    /// SPEC-035 R6: 30 min si la temporada vigente tiene un cruce sin resolver que ya empezó o empieza en menos de
    /// <see cref="KnockoutLookahead"/>; si no, 6 h. Sin temporada vigente, 6 h.
    /// </summary>
    private async Task<TimeSpan> GetKnockoutSyncIntervalAsync(League league, IUnitOfWork unitOfWork, DateTime nowUtc, CancellationToken ct)
    {
        var season = await unitOfWork.Seasons.GetCurrentSeasonAsync(league.Id);
        if (season is null) return KnockoutIdleSyncInterval;

        var nodes = await unitOfWork.Liguilla.GetNodesBySeasonAsync(season.Id, ct);
        var horizonUtc = nowUtc + KnockoutLookahead;
        var staleBeforeUtc = nowUtc - KnockoutStaleAfter;
        var hasUpcomingTie = nodes is not null && nodes.Any(n =>
            !n.IsResolved && n.KickoffUtc.HasValue
            && n.KickoffUtc.Value <= horizonUtc && n.KickoffUtc.Value >= staleBeforeUtc);

        return hasUpcomingTie ? KnockoutSyncInterval : KnockoutIdleSyncInterval;
    }

    /// <summary>Indica si la liga tiene quinielas activas (no archivadas). Se consulta una vez por liga y ciclo (SPEC-035 R7).</summary>
    private static async Task<bool> HasActiveQuinielasAsync(int leagueId, IUnitOfWork unitOfWork, Dictionary<int, bool> cache)
    {
        if (cache.TryGetValue(leagueId, out var cached)) return cached;

        var quinielas = await unitOfWork.Quinielas.GetByLeagueIdAsync(leagueId);
        var hasActive = quinielas is not null && quinielas.Any(q => q.IsActive && q.ArchivedAt == null);
        cache[leagueId] = hasActive;
        return hasActive;
    }

    /// <summary>
    /// Sincroniza la jornada desde ESPN según la cadencia de SPEC-035 (R4, R5 y R7). Devuelve true si llamó a ESPN.
    /// Con ventana activa y quinielas se usa SyncWeekLiveAsync, salvo que el mantenimiento esté vencido y permitido:
    /// en ese caso gana SyncWeekAsync en ese ciclo.
    /// </summary>
    private async Task<bool> SyncEspnWeekIfDueAsync(
        Week week,
        List<Match> matchesBefore,
        bool isMatchWindowActive,
        bool leagueHasActiveQuinielas,
        IEspnSyncService espnSync,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var maintenanceInterval = leagueHasActiveQuinielas ? WeekMaintenanceInterval : WeekIdleMaintenanceInterval;
        var oldestSync = matchesBefore.Count > 0 ? matchesBefore.Min(m => m.LastSyncUtc) : DateTime.MinValue;
        // Una jornada sin partidos cuenta como vencida; el próximo intento permitido lo fija el intento anterior.
        var isMaintenanceDue = matchesBefore.Count == 0 || (nowUtc - oldestSync) >= maintenanceInterval;
        var maintenanceAllowed = isMaintenanceDue && IsWeekSyncAllowed(week.Id, nowUtc);

        if (isMatchWindowActive && leagueHasActiveQuinielas && !maintenanceAllowed)
        {
            await espnSync.SyncWeekLiveAsync(week.Id, ct);
            return true;
        }

        if (!maintenanceAllowed)
        {
            return false;
        }

        _logger.LogInformation("[EspnLiveWorker] Sincronizando jornada {0} (ID={1}) desde ESPN (VentanaActiva={2}, Mantenimiento=True)...",
            week.WeekNumber, week.Id, isMatchWindowActive);

        SyncResult? result;
        try
        {
            result = await espnSync.SyncWeekAsync(week.Id, ct);
        }
        catch (Exception)
        {
            RecordWeekSyncAttempt(week.Id, nowUtc + WeekSyncRetryInterval);
            throw;
        }

        // Un resultado null cuenta como fallo. Un resultado vacío con ESPN respondiendo bien espera el mantenimiento (SPEC-035 R3/R4).
        var settled = result?.IsSuccess == true || result?.ProviderReturnedEmpty == true;
        RecordWeekSyncAttempt(week.Id, nowUtc + (settled ? maintenanceInterval : WeekSyncRetryInterval));
        return true;
    }

    private bool IsWeekSyncAllowed(int weekId, DateTime nowUtc)
    {
        lock (_weekSyncLock)
        {
            return !_nextWeekSyncAttemptUtc.TryGetValue(weekId, out var nextAttemptUtc) || nowUtc >= nextAttemptUtc;
        }
    }

    private void RecordWeekSyncAttempt(int weekId, DateTime nextAttemptUtc)
    {
        lock (_weekSyncLock)
        {
            _nextWeekSyncAttemptUtc[weekId] = nextAttemptUtc;
        }
    }

    /// <summary>
    /// Ejecuta una iteración del ciclo de vida: bloqueo, sincronización inteligente, notificaciones y cierre de jornada.
    /// Retorna true si hay partidos activos en juego (para usar sondeo rápido de 2 min).
    /// </summary>
    public async Task<bool> ProcessAutomationCycleAsync(
        IUnitOfWork unitOfWork,
        IEspnSyncService espnSync,
        INotificationDispatcher dispatcher,
        IScoringApplication scoringApp,
        CancellationToken ct,
        IBulletinApplication? bulletinApp = null)
    {
        var hasActiveMatches = false;
        var allPendingMatches = new List<Match>();
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var activeQuinielaCache = new Dictionary<int, bool>();

        // 1. Obtener temporadas activas
        var seasons = (await unitOfWork.Seasons.GetAllAsync()).Where(s => s.Active).ToList();
        if (seasons.Count == 0)
        {
            NextSuggestedDelay = TimeSpan.FromHours(4);
            return false;
        }

        foreach (var season in seasons)
        {
            // Las jornadas de Liguilla/Playoffs o etapas de llave no se procesan para quinielas de temporada regular (SPEC-020 / SPEC-028)
            var seasonLeague = await unitOfWork.Leagues.GetAsync(season.LeagueId);
            var usesEspn = seasonLeague == null || seasonLeague.UsesEspn;
            var knockoutStageIds = await GetKnockoutStageIdsAsync(season.Id, usesEspn, unitOfWork);

            var seasonWeeks = (await unitOfWork.Weeks.GetBySeasonIdAsync(season.Id))
                .Where(w => w.Active)
                .OrderBy(w => w.WeekNumber)
                .ToList();

            var weeks = seasonWeeks
                .Where(w => w.Status == "PUBLISHED" || w.Status == "LOCKED")
                .Where(w => !IsExcludedRegularWeek(w, seasonLeague, knockoutStageIds))
                .ToList();

            // Self-healing: Si no hay ninguna jornada en juego o publicada en la temporada regular,
            // verificar si la última jornada calificada (SCORED) tiene una semana siguiente en DRAFT
            // que deba publicarse automáticamente para que no quede estancada.
            if (weeks.Count == 0)
            {
                var lastScoredWeek = seasonWeeks
                    .Where(w => w.Status == "SCORED")
                    .Where(w => !IsExcludedRegularWeek(w, seasonLeague, knockoutStageIds))
                    .OrderByDescending(w => w.WeekNumber)
                    .FirstOrDefault();

                Week? nextDraftWeek = null;
                if (usesEspn)
                {
                    var targetNextWeekNumber = lastScoredWeek != null ? lastScoredWeek.WeekNumber + 1 : 1;
                    var candidate = seasonWeeks.FirstOrDefault(w =>
                        w.WeekNumber == targetNextWeekNumber &&
                        string.Equals(w.Status, "DRAFT", StringComparison.OrdinalIgnoreCase));

                    if (candidate != null && !IsExcludedRegularWeek(candidate, seasonLeague, knockoutStageIds))
                    {
                        nextDraftWeek = candidate;
                    }
                }
                else
                {
                    var lastScoredNumber = lastScoredWeek?.WeekNumber ?? 0;
                    nextDraftWeek = await FindNextProviderDraftWeekAsync(seasonWeeks, lastScoredNumber, knockoutStageIds, unitOfWork);
                }

                if (nextDraftWeek != null)
                {
                    _logger.LogInformation("[EspnLiveWorker] Self-healing: Temporada '{0}' sin jornadas activas. Auto-publicando jornada {1} (ID={2}).",
                        season.Name, nextDraftWeek.WeekNumber, nextDraftWeek.Id);
                    var quinielas = await GetQuinielasForWeekAsync(nextDraftWeek, season, unitOfWork);
                    await PublishNextWeekInternalAsync(nextDraftWeek, quinielas, unitOfWork, espnSync, dispatcher, ct, usesEspn);
                    weeks.Add(nextDraftWeek);
                }
            }

            foreach (var week in weeks)
            {
                try
                {
                    var matchesBefore = (await unitOfWork.Matches.GetByWeekIdAsync(week.Id)).ToList();

                    // A. Verificar arranque del 1er partido (PUBLISHED -> LOCKED + Autofill)
                    var firstMatchDate = matchesBefore.OrderBy(m => m.DateUtc).FirstOrDefault()?.DateUtc;
                    var effectiveFirstGameUtc = week.FirstGameUtc ?? firstMatchDate;

                    var shouldLock = week.Status == "PUBLISHED" && (
                        (effectiveFirstGameUtc.HasValue && nowUtc >= effectiveFirstGameUtc.Value) ||
                        matchesBefore.Any(m => string.Equals(m.StatusState, "in", StringComparison.OrdinalIgnoreCase) ||
                                               string.Equals(m.StatusState, "post", StringComparison.OrdinalIgnoreCase))
                    );

                    if (shouldLock)
                    {
                        await LockWeekAndAutofillAsync(week, season, unitOfWork, dispatcher, ct);
                    }

                    // B. Sincronización inteligente con ESPN:
                    // 1) Ventana activa de juego: partidos en vivo ("in") o que arrancan en <= 20 min o en curso (hasta 3.5h sin concluir)
                    var isMatchWindowActive = matchesBefore.Any(m =>
                        string.Equals(m.StatusState, "in", StringComparison.OrdinalIgnoreCase) ||
                        (!string.Equals(m.StatusState, "post", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(m.StatusState, "postponed", StringComparison.OrdinalIgnoreCase) &&
                         nowUtc >= m.DateUtc.AddMinutes(-20) &&
                         nowUtc <= m.DateUtc.AddHours(3.5))
                    );

                    // 2) Solo ligas ESPN. Con quinielas activas la ventana se sondea con SyncWeekLiveAsync en cada ciclo;
                    //    el mantenimiento (SyncWeekAsync) se intenta como máximo cada 6 h y, si falla, a los 30 min.
                    //    Sin quinielas activas solo hay mantenimiento, cada 24 h (SPEC-035 R4 y R7).
                    var leagueHasActiveQuinielas = usesEspn && await HasActiveQuinielasAsync(season.LeagueId, unitOfWork, activeQuinielaCache);
                    // Las ligas de proveedor (no ESPN) conservan su comportamiento; una liga ESPN sin quinielas no provoca sondeo.
                    var leagueWatched = !usesEspn || leagueHasActiveQuinielas;

                    var shouldSyncWithEspn = usesEspn && await SyncEspnWeekIfDueAsync(
                        week, matchesBefore, isMatchWindowActive, leagueHasActiveQuinielas, espnSync, nowUtc, ct);

                    // Trabajar con el estado más actualizado de los partidos
                    var matchesCurrent = shouldSyncWithEspn
                        ? (await unitOfWork.Matches.GetByWeekIdAsync(week.Id)).ToList()
                        : matchesBefore;

                    if (isMatchWindowActive && leagueWatched)
                    {
                        hasActiveMatches = true;
                    }

                    // C. Detectar partidos concluidos (StatusState == "post") y notificar de forma idempotente vía logs persistentes
                    var finishedMatches = matchesCurrent.Where(m =>
                        string.Equals(m.StatusState, "post", StringComparison.OrdinalIgnoreCase)
                    ).ToList();

                    if (finishedMatches.Count > 0)
                    {
                        await NotifyFinishedMatchesAsync(finishedMatches, week, season, unitOfWork, dispatcher, ct);
                    }

                    // D. Verificar si la jornada concluyó por completo (todos los partidos en "post" o "postponed")
                    var allFinished = matchesCurrent.Count > 0 && matchesCurrent.All(m =>
                        string.Equals(m.StatusState, "post", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(m.StatusState, "postponed", StringComparison.OrdinalIgnoreCase)
                    );

                    if (allFinished && week.Status == "LOCKED")
                    {
                        await CloseAndScoreWeekAsync(week, season, unitOfWork, scoringApp, dispatcher, espnSync, ct, usesEspn, bulletinApp);
                    }

                    // Coleccionar partidos pendientes para calcular el tiempo óptimo de sueño (una liga ESPN sin quinielas no cuenta)
                    if (leagueWatched) allPendingMatches.AddRange(matchesCurrent.Where(m =>
                        !string.Equals(m.StatusState, "post", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(m.StatusState, "postponed", StringComparison.OrdinalIgnoreCase)
                    ));
                }
                catch (Exception weekEx)
                {
                    _logger.LogError("[EspnLiveWorker] Error procesando jornada {0} (ID={1}): {2}", week.WeekNumber, week.Id, weekEx.Message);
                }
            }
        }

        // 2. Calcular retardo óptimo para el siguiente ciclo cuando no hay partidos en juego
        if (allPendingMatches.Count > 0)
        {
            var nextMatch = allPendingMatches.OrderBy(m => m.DateUtc).First();
            var timeUntilKickoff = nextMatch.DateUtc - nowUtc;

            if (timeUntilKickoff <= TimeSpan.FromMinutes(20))
            {
                NextSuggestedDelay = TimeSpan.FromMinutes(2);
            }
            else if (timeUntilKickoff <= TimeSpan.FromHours(2))
            {
                var delay = timeUntilKickoff - TimeSpan.FromMinutes(20);
                NextSuggestedDelay = delay < TimeSpan.FromMinutes(2) ? TimeSpan.FromMinutes(2) : delay;
            }
            else
            {
                NextSuggestedDelay = TimeSpan.FromHours(2);
            }
        }
        else
        {
            NextSuggestedDelay = TimeSpan.FromHours(3);
        }

        return hasActiveMatches;
    }

    /// <summary>
    /// Quinielas activas de la liga a las que aplica la jornada: solo las de su misma temporada en juego,
    /// para no autollenar, notificar ni calificar jornadas de otra temporada (H-010).
    /// </summary>
    private async Task<List<Quiniela>> GetQuinielasForWeekAsync(Week week, Season season, IUnitOfWork unitOfWork)
    {
        var leagueQuinielas = (await unitOfWork.Quinielas.GetByLeagueIdAsync(season.LeagueId)).Where(q => q.IsActive && q.ArchivedAt == null).ToList();
        var result = new List<Quiniela>();

        foreach (var quiniela in leagueQuinielas)
        {
            var quinielaPicks = await unitOfWork.Picks.GetAllPicksForQuinielaAsync(quiniela.Id);
            if (QuinielaSeasonResolver.AppliesToWeek(quiniela, quinielaPicks, week))
            {
                result.Add(quiniela);
            }
            else
            {
                _logger.LogInformation("[EspnLiveWorker] Quiniela ID={0} omitida: la jornada {1} (ID={2}) es de otra temporada.", quiniela.Id, week.WeekNumber, week.Id);
            }
        }

        return result;
    }

    private async Task LockWeekAndAutofillAsync(
        Week week,
        Season season,
        IUnitOfWork unitOfWork,
        INotificationDispatcher dispatcher,
        CancellationToken ct)
    {
        _logger.LogInformation("[EspnLiveWorker] Bloqueando jornada {0} (ID={1}) por inicio de partido.", week.WeekNumber, week.Id);
        week.Status = "LOCKED";
        week.LockedAt = DateTime.UtcNow;
        // UpdateAsync y no Update: si la jornada se acaba de publicar en este ciclo, EF ya rastrea otra instancia con el mismo Id.
        await unitOfWork.Weeks.UpdateAsync(week);
        await unitOfWork.Save(ct);

        // Quinielas activas de la liga cuya temporada en juego es la de esta jornada
        var quinielas = await GetQuinielasForWeekAsync(week, season, unitOfWork);
        var matches = (await unitOfWork.Matches.GetByWeekIdAsync(week.Id)).ToList();
        var league = await unitOfWork.Leagues.GetAsync(season.LeagueId);
        var sport = league != null ? await unitOfWork.Sports.GetAsync(league.SportId) : null;
        bool allowsDraw = sport?.HasDraw ?? true;

        foreach (var quiniela in quinielas)
        {
            var members = (await unitOfWork.QuinielaMembers.GetMembersAsync(quiniela.Id)).ToList();
            var existingPicks = (await unitOfWork.Picks.GetAllPicksForWeekAsync(quiniela.Id, week.Id)).ToList();
            var existingLookup = existingPicks.Select(p => (p.MemberId, p.MatchId)).ToHashSet();

            var autofilledCount = 0;
            foreach (var member in members)
            {
                foreach (var match in matches)
                {
                    if (!existingLookup.Contains((member.Id, match.Id)))
                    {
                        var homeAbbr = match.HomeTeam?.Abbreviation ?? "LOC";
                        var awayAbbr = match.AwayTeam?.Abbreviation ?? "VIS";

                        string pickSelection;
                        if (allowsDraw)
                        {
                            var rnd = Random.Shared.Next(3);
                            pickSelection = rnd switch
                            {
                                0 => homeAbbr,
                                1 => awayAbbr,
                                _ => "EMPATE"
                            };
                        }
                        else
                        {
                            pickSelection = Random.Shared.Next(2) == 0 ? homeAbbr : awayAbbr;
                        }

                        await unitOfWork.Picks.InsertAsync(new Pick
                        {
                            QuinielaId = quiniela.Id,
                            MemberId = member.Id,
                            MatchId = match.Id,
                            PickAbbr = pickSelection,
                            IsAutoFilled = true,
                            Active = true,
                            Created = DateTime.UtcNow
                        });

                        autofilledCount++;
                    }
                }
            }

            if (autofilledCount > 0)
            {
                await unitOfWork.Save(ct);
                _logger.LogInformation("[EspnLiveWorker] Quiniela ID={0}: se generaron {1} pronósticos por autollenado.", quiniela.Id, autofilledCount);
            }

            // Notificación push a los miembros de la quiniela (SPEC-030: por el dispatcher, categoría Deadline).
            // SPEC-030 (defecto 1): la clave lleva la quiniela porque este despacho recorre las quinielas
            // una por una; si compartieran clave, el cierre avisado a una quiniela silenciaría a las demás.
            var content = new NotificationContent(
                NotificationCategories.Deadline,
                $"DEADLINE_LOCKED:w{week.Id}:q{quiniela.Id}",
                $"🔒 {week.DisplayName} {week.Agree("bloqueada", "bloqueados")}",
                "¡Ha comenzado el primer partido! Los pronósticos están bloqueados y han sido revelados.",
                $"/fixtures?weekId={week.Id}",
                new { type = "week_locked", weekId = week.Id, weekNumber = week.WeekNumber });

            await dispatcher.DispatchBroadcastAsync(new NotificationBroadcast(new[] { quiniela.Id }, content), ct);
        }
    }

    private async Task NotifyFinishedMatchesAsync(
        List<Match> finishedMatches,
        Week week,
        Season season,
        IUnitOfWork unitOfWork,
        INotificationDispatcher dispatcher,
        CancellationToken ct)
    {
        // SPEC-020: solo las quinielas a las que aplica la jornada (misma temporada, no archivadas)
        var quinielas = await GetQuinielasForWeekAsync(week, season, unitOfWork);
        var todayLocalStr = DateTime.UtcNow.AddHours(-6).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        foreach (var match in finishedMatches)
        {
            var homeAbbr = match.HomeTeam?.Abbreviation ?? "LOC";
            var awayAbbr = match.AwayTeam?.Abbreviation ?? "VIS";
            var homeScore = match.HomeScore;
            var awayScore = match.AwayScore;
            var winnerAbbr = match.WinnerAbbr ?? (homeScore > awayScore ? homeAbbr : (awayScore > homeScore ? awayAbbr : "EMPATE"));

            var scoreDesc = $"{homeAbbr} {homeScore} - {awayScore} {awayAbbr}";

            foreach (var quiniela in quinielas)
            {
                // Idempotencia: Verificar si ya se notificó este partido para esta quiniela
                var alreadySent = await unitOfWork.PushNotificationLogs.HasMatchFinishedBeenSentAsync(match.Id, quiniela.Id, ct);
                if (alreadySent) continue;

                // Ventana de seguridad: Si el partido concluyó hace más de 12 horas, registrar log sin despachar push para evitar spam
                if (match.DateUtc < DateTime.UtcNow.AddHours(-12))
                {
                    await unitOfWork.PushNotificationLogs.InsertAsync(new PushNotificationLog
                    {
                        NotificationType = $"MATCH_FINISHED_{match.Id}",
                        WeekId = week.Id,
                        QuinielaId = quiniela.Id,
                        UserId = null,
                        DateLocal = todayLocalStr,
                        Title = $"Resultado en {quiniela.Name}: {scoreDesc}",
                        Message = $"Partido {homeAbbr} vs {awayAbbr} finalizado ({scoreDesc})",
                        DeliveredCount = 0,
                        SentAtUtc = DateTime.UtcNow,
                        Active = true
                    });
                    await unitOfWork.Save(ct);
                    continue;
                }

                var members = (await unitOfWork.QuinielaMembers.GetMembersAsync(quiniela.Id)).ToDictionary(m => m.Id);
                var picks = (await unitOfWork.Picks.GetAllPicksForWeekAsync(quiniela.Id, week.Id))
                    .Where(p => p.MatchId == match.Id)
                    .ToList();

                var deliveredTotal = 0;

                foreach (var pick in picks)
                {
                    if (!members.TryGetValue(pick.MemberId, out var member)) continue;

                    var isHit = string.Equals(pick.PickAbbr, winnerAbbr, StringComparison.OrdinalIgnoreCase);

                    // Formateo según SPEC-006 indicando claramente la quiniela y puntuación correcta:
                    // A quien acertó: "🎉 ¡Acertaste en {quiniela.Name}!" -> "¡Excelente pronóstico! América 2 - 1 Chivas."
                    // A quien falló:   "❌ Fallaste en {quiniela.Name}" -> "Ganó América: América 2 - 1 Chivas." o "Empate: ..."
                    string title;
                    string message;

                    if (isHit)
                    {
                        title = $"🎉 ¡Acertaste en {quiniela.Name}!";
                        message = $"¡Excelente pronóstico! {scoreDesc}.";
                    }
                    else
                    {
                        title = $"❌ Fallaste en {quiniela.Name}";
                        var winnerText = winnerAbbr == "EMPATE" ? "Empate" : $"Ganó {winnerAbbr}";
                        message = $"{winnerText}: {scoreDesc}.";
                    }

                    // SPEC-030: resultado por usuario (categoría Result); bandeja/digest los decide el dispatcher.
                    var content = new NotificationContent(
                        NotificationCategories.Result,
                        $"RESULT:m{match.Id}:q{quiniela.Id}",
                        title,
                        message,
                        $"/fixtures?weekId={week.Id}",
                        new
                        {
                            type = "match_finished",
                            matchId = match.Id,
                            quinielaId = quiniela.Id,
                            isHit,
                            winner = winnerAbbr,
                            score = scoreDesc
                        });

                    var summary = await dispatcher.DispatchToUserAsync(new NotificationRequest(member.UserId, quiniela.Id, content), ct);
                    deliveredTotal += summary.PushesDelivered;
                }

                // Registrar en PushNotificationLogs para garantizar idempotencia persistente ante reinicios o syncs
                await unitOfWork.PushNotificationLogs.InsertAsync(new PushNotificationLog
                {
                    NotificationType = $"MATCH_FINISHED_{match.Id}",
                    WeekId = week.Id,
                    QuinielaId = quiniela.Id,
                    UserId = null,
                    DateLocal = todayLocalStr,
                    Title = $"Resultado en {quiniela.Name}: {scoreDesc}",
                    Message = $"Partido {homeAbbr} vs {awayAbbr} finalizado ({scoreDesc})",
                    DeliveredCount = deliveredTotal,
                    SentAtUtc = DateTime.UtcNow,
                    Active = true
                });

                await unitOfWork.Save(ct);

                _logger.LogInformation("[EspnLiveWorker] Notificaciones de partido finalizado enviadas para Match ID={0} ({1}) en Quiniela '{2}' ({3} entregados).",
                    match.Id, scoreDesc, quiniela.Name, deliveredTotal);
            }
        }
    }

    private async Task CloseAndScoreWeekAsync(
        Week week,
        Season season,
        IUnitOfWork unitOfWork,
        IScoringApplication scoringApp,
        INotificationDispatcher dispatcher,
        IEspnSyncService espnSync,
        CancellationToken ct,
        bool usesEspn = true,
        IBulletinApplication? bulletinApp = null)
    {
        _logger.LogInformation("[EspnLiveWorker] Concluyendo y calificando jornada {0} (ID={1}).", week.WeekNumber, week.Id);

        var quinielas = await GetQuinielasForWeekAsync(week, season, unitOfWork);

        // En la última jornada regular el anuncio es el top 3 GENERAL de la quiniela (lo envía AnnounceMissingPodiumsAsync),
        // no el podio semanal.
        var scoredLeague = await unitOfWork.Leagues.GetAsync(season.LeagueId);
        var isFinalRegularWeek = IsFinalRegularWeek(scoredLeague, week);

        foreach (var quiniela in quinielas)
        {
            // Ejecutar el motor de puntuación y galardones
            var adminUserId = quiniela.OwnerId;
            var scoreResult = await scoringApp.ScoreWeekAsync(quiniela.Id, week.Id, adminUserId);

            if (scoreResult != null && scoreResult.isSuccess)
            {
                _logger.LogInformation("[EspnLiveWorker] Quiniela {0}: Calificación completada con éxito.", quiniela.Name);

                var podiumLine = isFinalRegularWeek ? null : await BuildPodiumLineAsync(bulletinApp, quiniela.Id, week.Id);

                var scoredTitle = $"🏆 ¡{week.DisplayName} {week.Agree("finalizada", "finalizados")}!";
                var scoredMessage = podiumLine is null
                    ? "Se han calculado los resultados, galardones y la tabla de posiciones."
                    : $"Podio: {podiumLine}. Revisa los resultados, galardones y la tabla de posiciones.";

                // SPEC-030: tabla de posiciones por broadcast (categoría Standings).
                // (defecto 1) La clave lleva la quiniela: este despacho ocurre dentro del bucle por
                // quiniela y una clave compartida dejaría sin tabla a las demás quinielas del usuario.
                var content = new NotificationContent(
                    NotificationCategories.Standings,
                    $"STANDINGS:w{week.Id}:q{quiniela.Id}",
                    scoredTitle,
                    scoredMessage,
                    "/standings",
                    new { type = "week_scored", weekId = week.Id, weekNumber = week.WeekNumber });

                var summary = await dispatcher.DispatchBroadcastAsync(new NotificationBroadcast(new[] { quiniela.Id }, content), ct);

                if (podiumLine is not null)
                {
                    // Evita que el barrido de podios repita el anuncio de esta jornada
                    await unitOfWork.PushNotificationLogs.InsertAsync(BuildPodiumLog(week, quiniela.Id, scoredTitle, scoredMessage, summary.PushesDelivered));
                }
            }
            else
            {
                _logger.LogWarning("[EspnLiveWorker] Quiniela {0}: No se pudo calificar automáticamente: {1}", quiniela.Name, scoreResult?.Message ?? "Error desconocido");
            }
        }

        if (week.Status != "SCORED")
        {
            week.Status = "SCORED";
            week.ScoredAt = DateTime.UtcNow;
            await unitOfWork.Weeks.UpdateAsync(week);
            await unitOfWork.Save(ct);
        }

        // Auto-publicar la siguiente jornada si existe y está en DRAFT
        try
        {
            var seasonWeeks = (await unitOfWork.Weeks.GetBySeasonIdAsync(season.Id))
                .Where(w => w.Active)
                .OrderBy(w => w.WeekNumber)
                .ToList();
            var league = await unitOfWork.Leagues.GetAsync(season.LeagueId);

            if (usesEspn)
            {
                var nextWeekNumber = week.WeekNumber + 1;
                var nextWeek = seasonWeeks.FirstOrDefault(w => w.WeekNumber == nextWeekNumber);

                if (nextWeek != null && league?.IsPlayoffWeek(nextWeek.WeekNumber) == true)
                {
                    // Fin de la temporada regular: la Liguilla se juega aparte (SPEC-017), no se publica para picks
                    _logger.LogInformation("[EspnLiveWorker] Jornada {0} es de Liguilla: no se publica (fin de temporada regular).", nextWeek.WeekNumber);
                }
                else if (nextWeek != null && string.Equals(nextWeek.Status, "DRAFT", StringComparison.OrdinalIgnoreCase))
                {
                    await PublishNextWeekInternalAsync(nextWeek, quinielas, unitOfWork, espnSync, dispatcher, ct, usesEspn);
                }
            }
            else
            {
                var knockoutStageIds = await GetKnockoutStageIdsAsync(season.Id, usesEspn: false, unitOfWork);
                var nextWeek = await FindNextProviderDraftWeekAsync(seasonWeeks, week.WeekNumber, knockoutStageIds, unitOfWork);

                if (nextWeek != null)
                {
                    await PublishNextWeekInternalAsync(nextWeek, quinielas, unitOfWork, espnSync, dispatcher, ct, usesEspn);
                }
            }
        }
        catch (Exception pubEx)
        {
            _logger.LogError("[EspnLiveWorker] Error al intentar auto-publicar la siguiente jornada: {0}", pubEx.Message);
        }
    }

    private static PushNotificationLog BuildPodiumLog(Week week, int quinielaId, string title, string message, int delivered, string type = "WEEK_PODIUM") => new()
    {
        NotificationType = type,
        WeekId = week.Id,
        QuinielaId = quinielaId,
        UserId = null,
        DateLocal = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        Title = title,
        Message = message,
        DeliveredCount = delivered,
        SentAtUtc = DateTime.UtcNow,
        Active = true
    };

    /// <summary>
    /// Anuncia el podio de las jornadas calificadas en las últimas 72 h cuyo push de finalización salió sin podio
    /// (calificadas antes de existir esta función, o cuando el boletín no estaba listo). Idempotente por quiniela y jornada.
    /// </summary>
    public async Task<int> AnnounceMissingPodiumsAsync(
        IUnitOfWork unitOfWork,
        INotificationDispatcher dispatcher,
        IBulletinApplication? bulletinApp,
        DateTime nowUtc,
        CancellationToken ct,
        IScoringApplication? scoringApp = null)
    {
        if (bulletinApp is null && scoringApp is null) return 0;

        var sent = 0;
        var seasons = (await unitOfWork.Seasons.GetAllAsync()).Where(s => s.Active).ToList();

        foreach (var season in seasons)
        {
            var recentScored = (await unitOfWork.Weeks.GetBySeasonIdAsync(season.Id))
                .Where(w => w.Active && string.Equals(w.Status, "SCORED", StringComparison.OrdinalIgnoreCase)
                            && w.ScoredAt.HasValue && w.ScoredAt.Value >= nowUtc.AddHours(-72))
                .ToList();

            foreach (var week in recentScored)
            {
                var quinielas = await GetQuinielasForWeekAsync(week, season, unitOfWork);
                var weekLeague = await unitOfWork.Leagues.GetAsync(season.LeagueId);
                var isFinalRegularWeek = IsFinalRegularWeek(weekLeague, week);

                foreach (var quiniela in quinielas)
                {
                    if (isFinalRegularWeek)
                    {
                        // Última jornada regular: se anuncia el top 3 GENERAL de la quiniela, no el podio semanal
                        if (await unitOfWork.PushNotificationLogs.HasSeasonPodiumBeenSentAsync(week.Id, quiniela.Id, ct)) continue;

                        var seasonLine = await BuildSeasonPodiumLineAsync(scoringApp, quiniela.Id, week.Id);
                        if (seasonLine is null) continue;

                        var seasonPayload = new PushNotificationPayload(
                            Title: "🏆 ¡Tenemos campeones de la quiniela!",
                            Message: $"Terminó la fase regular de {quiniela.Name} y el top 3 general quedó así: {seasonLine}. ¡Felicidades!",
                            Url: "/standings",
                            Data: new { type = "season_podium", weekId = week.Id, weekNumber = week.WeekNumber, quinielaId = quiniela.Id }
                        );

                        var seasonSummary = await dispatcher.DispatchBroadcastAsync(new NotificationBroadcast(
                            new[] { quiniela.Id },
                            new NotificationContent(
                                NotificationCategories.Standings,
                                $"SEASON_PODIUM:w{week.Id}:q{quiniela.Id}",
                                seasonPayload.Title,
                                seasonPayload.Message,
                                seasonPayload.Url,
                                seasonPayload.Data)), ct);
                        var seasonDelivered = seasonSummary.PushesDelivered;
                        await unitOfWork.PushNotificationLogs.InsertAsync(BuildPodiumLog(week, quiniela.Id, seasonPayload.Title, seasonPayload.Message, seasonDelivered, "SEASON_PODIUM"));
                        await unitOfWork.Save(ct);

                        _logger.LogInformation("[EspnLiveWorker] Top 3 general anunciado en Quiniela '{0}' ({1} entregados).", quiniela.Name, seasonDelivered);
                        sent++;
                        continue;
                    }

                    if (await unitOfWork.PushNotificationLogs.HasWeekPodiumBeenSentAsync(week.Id, quiniela.Id, ct)) continue;

                    var podiumLine = await BuildPodiumLineAsync(bulletinApp, quiniela.Id, week.Id);
                    if (podiumLine is null) continue;

                    var payload = new PushNotificationPayload(
                        Title: $"🏅 ¡Así quedó el podio de {week.DisplayNameWithArticle}!",
                        Message: $"{podiumLine}. Mira cómo quedó la tabla y la crónica de la jornada en {quiniela.Name}.",
                        Url: "/standings",
                        Data: new { type = "week_podium", weekId = week.Id, weekNumber = week.WeekNumber, quinielaId = quiniela.Id }
                    );

                    var podiumSummary = await dispatcher.DispatchBroadcastAsync(new NotificationBroadcast(
                        new[] { quiniela.Id },
                        new NotificationContent(
                            NotificationCategories.Standings,
                            $"PODIUM:w{week.Id}:q{quiniela.Id}",
                            payload.Title,
                            payload.Message,
                            payload.Url,
                            payload.Data)), ct);
                    var delivered = podiumSummary.PushesDelivered;
                    await unitOfWork.PushNotificationLogs.InsertAsync(BuildPodiumLog(week, quiniela.Id, payload.Title, payload.Message, delivered));
                    await unitOfWork.Save(ct);

                    _logger.LogInformation("[EspnLiveWorker] Podio de la Jornada {0} anunciado en Quiniela '{1}' ({2} entregados).",
                        week.WeekNumber, quiniela.Name, delivered);
                    sent++;
                }
            }
        }

        return sent;
    }

    /// <summary>Nombre de jornada al inicio de oración: "La jornada 5", "Los cuartos de final inferior", "La semana 1".</summary>
    public static string WeekSentenceName(Week week) => week.DisplayNameSentence;

    internal static bool IsFinalRegularWeek(League? league, Week week) =>
        league is not null && league.UsesEspn && league.WeeksCount > 0 && week.WeekNumber == league.WeeksCount;

    /// <summary>
    /// Arma "🥇 A (66 aciertos) · 🥈 B · 🥉 C" con la tabla GENERAL de la quiniela al cierre de la jornada.
    /// </summary>
    internal async Task<string?> BuildSeasonPodiumLineAsync(IScoringApplication? scoringApp, int quinielaId, int weekId)
    {
        if (scoringApp is null) return null;

        try
        {
            var response = await scoringApp.GetStandingsAsync(quinielaId, weekId);
            var general = response?.Data?.GeneralStandings;
            if (response is null || !response.isSuccess || general is null || general.Count == 0) return null;

            var medals = new[] { "🥇", "🥈", "🥉" };
            var parts = general
                .Where(s => s.Points > 0)
                .OrderBy(s => s.Rank)
                .Take(3)
                .Select((s, i) =>
                {
                    var name = !string.IsNullOrWhiteSpace(s.DisplayName) ? s.DisplayName : s.Alias;
                    // SPEC-032: sin cartas se mantiene el texto de siempre; con cartas, los puntos totales.
                    return s.CardPoints == 0
                        ? $"{medals[i]} {name} ({s.Hits} aciertos)"
                        : $"{medals[i]} {name} ({s.Points} puntos)";
                })
                .ToList();

            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[EspnLiveWorker] No se pudo armar el top 3 general (jornada {0}): {1}", weekId, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Arma "🥇 A · 🥈 B · 🥉 C" con el podio del boletín de la jornada. Devuelve null si no se puede obtener
    /// (el push de jornada finalizada nunca debe fallar por esto).
    /// </summary>
    internal async Task<string?> BuildPodiumLineAsync(IBulletinApplication? bulletinApp, int quinielaId, int weekId)
    {
        if (bulletinApp is null) return null;

        try
        {
            var response = await bulletinApp.GetBulletinAsync(quinielaId, weekId);
            var podium = response?.Data?.Podium;
            if (response is null || !response.isSuccess || podium is null || podium.Count == 0) return null;

            var medals = new[] { "🥇", "🥈", "🥉" };
            var parts = podium
                .Where(p => p.Hits > 0)
                .OrderBy(p => p.Position)
                .Take(3)
                .Select(p =>
                {
                    var name = !string.IsNullOrWhiteSpace(p.DisplayName) ? p.DisplayName : p.Alias;
                    return $"{medals[Math.Clamp(p.Position, 1, 3) - 1]} {name} ({p.Hits})";
                })
                .ToList();

            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[EspnLiveWorker] No se pudo armar el podio de la jornada {0}: {1}", weekId, ex.Message);
            return null;
        }
    }

    private async Task PublishNextWeekInternalAsync(
        Week nextWeek,
        List<Quiniela> quinielas,
        IUnitOfWork unitOfWork,
        IEspnSyncService espnSync,
        INotificationDispatcher dispatcher,
        CancellationToken ct,
        bool usesEspn = true)
    {
        try
        {
            nextWeek.Status = "PUBLISHED";
            nextWeek.PublishedAt = DateTime.UtcNow;

            // Determinar FirstGameUtc inicial desde los partidos existentes
            var matches = (await unitOfWork.Matches.GetByWeekIdAsync(nextWeek.Id)).ToList();
            var firstMatchDate = matches.OrderBy(m => m.DateUtc).FirstOrDefault()?.DateUtc;
            if (firstMatchDate.HasValue)
            {
                nextWeek.FirstGameUtc = firstMatchDate.Value;
            }

            await unitOfWork.Weeks.UpdateAsync(nextWeek);
            await unitOfWork.Save(ct);
            _logger.LogInformation("[EspnLiveWorker] Siguiente jornada {0} (ID={1}) publicada automáticamente.", nextWeek.WeekNumber, nextWeek.Id);

            // Sincronizar partidos desde ESPN para la jornada recién publicada (solo ligas ESPN)
            if (usesEspn)
            {
                try
                {
                    await espnSync.SyncWeekAsync(nextWeek.Id, ct);
                    var syncedMatches = (await unitOfWork.Matches.GetByWeekIdAsync(nextWeek.Id)).ToList();
                    var syncedFirstMatch = syncedMatches.OrderBy(m => m.DateUtc).FirstOrDefault()?.DateUtc;
                    if (syncedFirstMatch.HasValue && nextWeek.FirstGameUtc != syncedFirstMatch.Value)
                    {
                        nextWeek.FirstGameUtc = syncedFirstMatch.Value;
                        await unitOfWork.Weeks.UpdateAsync(nextWeek);
                        await unitOfWork.Save(ct);
                    }
                }
                catch (Exception syncEx)
                {
                    _logger.LogWarning("[EspnLiveWorker] No se pudieron sincronizar partidos inmediatamente para la jornada {0}: {1}", nextWeek.WeekNumber, syncEx.Message);
                }
            }

            // Notificar a las quinielas que la nueva jornada está disponible para pronósticos.
            // SPEC-030: UN solo broadcast con todas las quinielas de la jornada; misma GroupKey que el
            // recordatorio del lunes (WEEK_OPEN:w{weekId}) para consolidar, y el token {quinielas} se
            // resuelve por usuario con los nombres de sus quinielas.
            if (quinielas.Count > 0)
            {
                var content = new NotificationContent(
                    NotificationCategories.WeekOpen,
                    $"WEEK_OPEN:w{nextWeek.Id}",
                    $"🟢 ¡{nextWeek.DisplayName} {nextWeek.Agree("disponible", "disponibles")}!",
                    $"{WeekSentenceName(nextWeek)} {nextWeek.Agree("ya está abierta", "ya están abiertos")} para ingresar pronósticos en {{quinielas}}.",
                    $"/fixtures?weekId={nextWeek.Id}",
                    new { type = "week_published", weekId = nextWeek.Id, weekNumber = nextWeek.WeekNumber });

                await dispatcher.DispatchBroadcastAsync(
                    new NotificationBroadcast(quinielas.Select(q => q.Id).ToList(), content), ct);
            }
        }
        catch (Exception pubEx)
        {
            _logger.LogError("[EspnLiveWorker] Error al intentar publicar la jornada {0}: {1}", nextWeek.WeekNumber, pubEx.Message);
        }
    }

    private static async Task<HashSet<int>> GetKnockoutStageIdsAsync(
        int seasonId,
        bool usesEspn,
        IUnitOfWork unitOfWork)
    {
        if (usesEspn)
        {
            return new HashSet<int>();
        }

        var stages = await unitOfWork.Stages.GetBySeasonAsync(seasonId);
        if (stages == null)
        {
            return new HashSet<int>();
        }

        return stages
            .Where(s => StageKinds.IsKnockout(s.Kind))
            .Select(s => s.Id)
            .ToHashSet();
    }

    private static bool IsExcludedRegularWeek(
        Week week,
        League? league,
        IReadOnlySet<int> knockoutStageIds)
    {
        if (league?.IsPlayoffWeek(week.WeekNumber) == true)
        {
            return true;
        }

        return week.StageId.HasValue && knockoutStageIds.Contains(week.StageId.Value);
    }

    private static async Task<Week?> FindNextProviderDraftWeekAsync(
        IReadOnlyList<Week> seasonWeeks,
        int afterWeekNumber,
        IReadOnlySet<int> knockoutStageIds,
        IUnitOfWork unitOfWork)
    {
        var candidates = seasonWeeks
            .Where(w => w.WeekNumber > afterWeekNumber)
            .Where(w => string.Equals(w.Status, "DRAFT", StringComparison.OrdinalIgnoreCase))
            .Where(w => !w.StageId.HasValue || !knockoutStageIds.Contains(w.StageId.Value))
            .OrderBy(w => w.WeekNumber);

        foreach (var candidate in candidates)
        {
            var matches = await unitOfWork.Matches.GetByWeekIdAsync(candidate.Id);
            if (matches?.Any() == true)
            {
                return candidate;
            }
        }

        return null;
    }
}
