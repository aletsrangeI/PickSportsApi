using System.Globalization;
using Common;
using Domain.Common;
using Domain.Entities;
using Interface.Persistence;
using Interface.UseCases;
using Interface.UseCases.Knockout;

namespace UseCases.Notifications;

public class QuinielaReminderApplication : IQuinielaReminderApplication
{
    // SPEC-027: formato de eliminatoria de la liga (League.KnockoutFormatCode)

    // Los textos explican qué es el Pick'em: no todos los miembros lo conocen.
    private const string FmfLiguillaTitle = "🏆 ¡Arrancó la Liguilla! Arma tu Pick'em";
    private const string FmfLiguillaMessageTemplate = "La fase regular terminó y ya están los equipos que pelean por el título. Ahora te toca a ti: en el Pick'em eliges quién avanza en cada llave hasta coronar al campeón de {0}. ¡Hazlo antes de que ruede el balón y demuestra que lo viste venir! ⚽";

    private const string PlayoffsTitle = "🏆 ¡Arrancan los Playoffs! Arma tu Pick'em";
    private const string PlayoffsMessageTemplate = "La temporada regular terminó y empieza lo bueno. En el Pick'em eliges quién avanza en cada ronda hasta coronar al campeón de {0}. ¡Arma tu bracket antes de que arranquen y demuestra que lo viste venir!";

    private const string OctavosDeFinalTitle = "🏆 ¡Llegaron los Octavos de Final! Arma tu Pick'em";
    private const string OctavosDeFinalMessageTemplate = "Quedó definido el cuadro de la fase final. En el Pick'em eliges quién avanza en cada cruce hasta coronar al campeón de {0}. ¡Arma tu bracket antes del primer silbatazo y demuestra que lo viste venir!";

    private static readonly TimeSpan LiguillaAnnouncementWindowStart = new(9, 0, 0);
    private static readonly TimeSpan LiguillaAnnouncementWindowEnd = new(21, 0, 0);

    private readonly IUnitOfWork _unitOfWork;
    private readonly INotificationDispatcher _dispatcher;
    private readonly IAppLogger<QuinielaReminderApplication> _logger;
    private readonly IKnockoutStrategyResolver _strategyResolver;

    public QuinielaReminderApplication(
        IUnitOfWork unitOfWork,
        INotificationDispatcher dispatcher,
        IAppLogger<QuinielaReminderApplication> logger,
        IKnockoutStrategyResolver strategyResolver)
    {
        _unitOfWork = unitOfWork;
        _dispatcher = dispatcher;
        _logger = logger;
        _strategyResolver = strategyResolver;
    }

    public static TimeZoneInfo GetMexicoTimeZone()
    {
        try
        {
            var tzId = OperatingSystem.IsWindows() ? "Central Standard Time (Mexico)" : "America/Mexico_City";
            return TimeZoneInfo.FindSystemTimeZoneById(tzId);
        }
        catch
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("America/Mexico_City");
            }
            catch
            {
                return TimeZoneInfo.CreateCustomTimeZone("Mexico_CST", TimeSpan.FromHours(-6), "Mexico CST", "Mexico CST");
            }
        }
    }

    public async Task<int> ProcessDailyRemindersAsync(DateTime? simulatedNowUtc = null, CancellationToken ct = default)
    {
        var nowUtc = simulatedNowUtc ?? DateTime.UtcNow;
        var tz = GetMexicoTimeZone();
        var localTime = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
        var todayDateStr = localTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var dayOfWeek = localTime.DayOfWeek;
        var timeOfDay = localTime.TimeOfDay;

        _logger.LogInformation("[QuinielaReminder] Iniciando ciclo de recordatorios para {0} (Local: {1:yyyy-MM-dd HH:mm:ss} {2}).",
            todayDateStr, localTime, dayOfWeek);

        var totalNotificationsSent = 0;

        // 1. Obtener ligas y quinielas activas
        var quinielas = (await _unitOfWork.Quinielas.GetAllAsync()).Where(q => q.IsActive && q.ArchivedAt == null).ToList();

        // SPEC-030 (spec 3.1 y 3.5): la apertura de jornada y la cartelera matutina se ACUMULAN durante
        // el ciclo (por jornada y quiniela) para despacharse al final UNA sola vez por jornada/día con
        // todas las quinielas del usuario; así un usuario en varias quinielas no pierde el aviso de
        // ninguna y ninguna quiniela silenciada puede reclamar la GroupKey de otra.
        var isMondayOpening = dayOfWeek == DayOfWeek.Monday && timeOfDay >= new TimeSpan(12, 0, 0);
        var isMatchdayRoundup = timeOfDay >= new TimeSpan(10, 30, 0);
        var weekOpenings = new List<WeekOpeningCandidate>();
        var roundups = new List<RoundupCandidate>();
        if (!quinielas.Any())
        {
            _logger.LogInformation("[QuinielaReminder] No hay quinielas activas para procesar.");
            return 0;
        }

        var seasons = (await _unitOfWork.Seasons.GetAllAsync()).Where(s => s.Active).ToList();
        var seasonsDict = seasons.ToDictionary(s => s.Id);

        foreach (var quiniela in quinielas)
        {
            // Obtener semanas asociadas a la liga de la quiniela
            // SPEC-020: con SeasonId solo se procesa esa temporada; con null, todas las de la liga (comportamiento anterior)
            var leagueSeasons = quiniela.SeasonId.HasValue
                ? new List<int> { quiniela.SeasonId.Value }
                : seasons.Where(s => quiniela.LeagueId.HasValue && s.LeagueId == quiniela.LeagueId.Value).Select(s => s.Id).ToList();
            if (!leagueSeasons.Any()) continue;

            foreach (var seasonId in leagueSeasons)
            {
                var weeks = (await _unitOfWork.Weeks.GetBySeasonIdAsync(seasonId)).Where(w => w.Active).ToList();

                // -------------------------------------------------------------
                // REGLA 1: LUNES (12:00 PM CST) - Apertura de Jornada Siguiente o Liguilla
                // -------------------------------------------------------------
                if (isMondayOpening)
                {
                    // SPEC-030 (spec 3.5): la apertura se acumula y se despacha al final del ciclo
                    // como UN broadcast por jornada con todas sus quinielas pendientes.
                    await CollectMondayOpeningAsync(quiniela, weeks, weekOpenings, ct);
                }

                // ---------------------------------------------------------------------------------------
                // REGLA 1B: ANUNCIO DE PICK'EM DE LIGUILLA - cualquier día, 09:00 a 21:00 hora de México.
                // El campo se siembra cuando ESPN publica los cruces, no necesariamente en lunes: en el Apertura 2026
                // se sembró el martes 00:22 y el aviso (solo lunes) no habría salido hasta el lunes siguiente.
                // La idempotencia (HasLiguillaAnnouncementBeenSentAsync) evita duplicados.
                // -----------------------------------------------------------------------------------------
                if (timeOfDay >= LiguillaAnnouncementWindowStart && timeOfDay < LiguillaAnnouncementWindowEnd)
                {
                    // El anuncio de Liguilla solo aplica a ligas con jornadas numeradas por ESPN: las ligas de
                    // otro proveedor (por ejemplo, PandaScore) no tienen un tope fijo de jornadas regulares y
                    // anunciarían "Llegó la Liguilla" por error (SPEC-028). Una liga nula conserva el aviso.
                    var seasonLeague = seasonsDict.TryGetValue(seasonId, out var seasonEntity)
                        ? await _unitOfWork.Leagues.GetAsync(seasonEntity.LeagueId)
                        : null;
                    if (seasonLeague == null || seasonLeague.UsesEspn)
                    {
                        totalNotificationsSent += await ProcessLiguillaAnnouncementAsync(quiniela, seasonId, weeks, todayDateStr, nowUtc, ct);
                    }
                }

                // -----------------------------------------------------------------------------------
                // REGLA 2: MARTES A VIERNES (11:00 AM CST) - Recordatorio a Rezagados con Picks Pendientes
                // -----------------------------------------------------------------------------------
                var isWeekdayReminder = dayOfWeek is DayOfWeek.Tuesday or DayOfWeek.Wednesday or DayOfWeek.Thursday or DayOfWeek.Friday;
                if (isWeekdayReminder && timeOfDay >= new TimeSpan(11, 0, 0))
                {
                    totalNotificationsSent += await ProcessIncompletePicksReminderAsync(quiniela, weeks, todayDateStr, nowUtc, ct);
                }

                // -------------------------------------------------------------------------
                // REGLA 3: DÍAS DE PARTIDO (10:30 AM CST) - Cartelera Matutina de Partidos
                // -------------------------------------------------------------------------
                if (isMatchdayRoundup)
                {
                    // SPEC-030 (spec 3.1): la cartelera se acumula y se despacha al final del ciclo
                    // como UN solo broadcast por día con todas las quinielas del usuario.
                    await CollectMatchdayMorningRoundupAsync(quiniela, weeks, tz, todayDateStr, roundups, ct);
                }

                // -----------------------------------------------------------------------------------
                // REGLA 4: 1 HORA ANTES DEL SILBATAZO INICIAL - Última llamada para rezagados
                // -----------------------------------------------------------------------------------
                totalNotificationsSent += await ProcessLastHourPicksReminderAsync(quiniela, weeks, todayDateStr, nowUtc, ct);
            }
        }

        // SPEC-030: despachos consolidados de apertura y cartelera, UNA vez por jornada / por día.
        if (isMondayOpening)
        {
            totalNotificationsSent += await DispatchMondayOpeningsAsync(weekOpenings, todayDateStr, nowUtc, ct);
        }

        if (isMatchdayRoundup)
        {
            totalNotificationsSent += await DispatchMatchdayMorningRoundupAsync(roundups, tz, todayDateStr, nowUtc, ct);
        }

        if (totalNotificationsSent > 0)
        {
            await _unitOfWork.Save(ct);
            _logger.LogInformation("[QuinielaReminder] Ciclo completado: {0} notificaciones registradas/despachadas.", totalNotificationsSent);
        }

        return totalNotificationsSent;
    }

    /// <summary>Candidato acumulado del ciclo: una (jornada, quiniela) que espera despacho consolidado.</summary>
    private sealed record WeekOpeningCandidate(Quiniela Quiniela, Week Week);

    /// <summary>Candidato de cartelera: una (jornada, quiniela) con partidos hoy y aún sin cartelera.</summary>
    private sealed record RoundupCandidate(Quiniela Quiniela, Week Week, List<Match> MatchesToday, bool IsEsports = false);

    /// <summary>
    /// REGLA 1 (parte 1): acumula las aperturas de jornada pendientes por (jornada, quiniela),
    /// respetando la idempotencia de siempre por PushNotificationLogs. El despacho consolidado
    /// ocurre al final del ciclo con todas las quinielas de cada jornada.
    /// </summary>
    private async Task CollectMondayOpeningAsync(
        Quiniela quiniela,
        List<Week> weeks,
        List<WeekOpeningCandidate> candidates,
        CancellationToken ct)
    {
        // La semana disponible para pronósticos es aquella en estado PUBLISHED
        var publishedWeeks = weeks.Where(w => w.Status == "PUBLISHED").OrderBy(w => w.WeekNumber).ToList();

        foreach (var week in publishedWeeks)
        {
            var alreadySent = await _unitOfWork.PushNotificationLogs.HasWeekOpenedBeenSentAsync(week.Id, quiniela.Id, ct);
            if (alreadySent) continue;

            candidates.Add(new WeekOpeningCandidate(quiniela, week));
        }
    }

    /// <summary>
    /// REGLA 1 (parte 2): despacha UNA apertura por jornada con TODAS las quinielas que la esperan
    /// (SPEC-030, spec 3.5): el dispatcher genera un push por usuario que nombra hasta 2 de sus
    /// quinielas y "y N más". La GroupKey WEEK_OPEN:w{weekId} se comparte a propósito con
    /// week_published del worker y del controlador: al usuario que ya recibió la apertura no se le
    /// repite (se elimina el doble aviso). El log de idempotencia sigue siendo uno por (jornada,
    /// quiniela) y conserva el nombre real de la quiniela.
    /// </summary>
    private async Task<int> DispatchMondayOpeningsAsync(
        List<WeekOpeningCandidate> candidates,
        string todayDateStr,
        DateTime nowUtc,
        CancellationToken ct)
    {
        if (candidates.Count == 0)
        {
            return 0;
        }

        var sentCount = 0;
        foreach (var weekGroup in candidates.GroupBy(c => c.Week.Id))
        {
            var week = weekGroup.First().Week;
            var quinielas = weekGroup.Select(c => c.Quiniela).DistinctBy(q => q.Id).ToList();

            var title = $"📋 ¡{week.DisplayName} {week.Agree("disponible", "disponibles")}!";

            // SPEC-030: UN solo broadcast por jornada; el token {quinielas} lo resuelve el dispatcher por usuario.
            var summary = await _dispatcher.DispatchBroadcastAsync(new NotificationBroadcast(
                quinielas.Select(q => q.Id).ToList(),
                new NotificationContent(
                    NotificationCategories.WeekOpen,
                    $"WEEK_OPEN:w{week.Id}",
                    title,
                    $"Ya puedes ingresar tus pronósticos para {week.DisplayNameWithArticle} en {{quinielas}}. ¡Haz tus picks con tiempo!",
                    $"/fixtures?weekId={week.Id}",
                    new { type = "week_opened", weekId = week.Id, weekNumber = week.WeekNumber })), ct);

            var delivered = summary.PushesDelivered;

            foreach (var quiniela in quinielas)
            {
                await _unitOfWork.PushNotificationLogs.InsertAsync(new PushNotificationLog
                {
                    NotificationType = "WEEK_OPENED",
                    WeekId = week.Id,
                    QuinielaId = quiniela.Id,
                    UserId = null,
                    DateLocal = todayDateStr,
                    Title = title,
                    Message = $"Ya puedes ingresar tus pronósticos para {week.DisplayNameWithArticle} en {quiniela.Name}. ¡Haz tus picks con tiempo!",
                    DeliveredCount = delivered,
                    SentAtUtc = nowUtc,
                    Active = true
                });
            }

            _logger.LogInformation("[QuinielaReminder] Notificación de apertura de la Jornada {0} enviada a {1} quiniela(s) ({2} entregados).",
                week.WeekNumber, quinielas.Count, delivered);

            sentCount += quinielas.Count;
        }

        return sentCount;
    }

    private async Task<int> ProcessLiguillaAnnouncementAsync(
        Quiniela quiniela,
        int seasonId,
        List<Week> weeks,
        string todayDateStr,
        DateTime nowUtc,
        CancellationToken ct)
    {
        // SPEC-027: el anuncio depende del formato de eliminatoria de la liga de la quiniela
        if (!quiniela.LeagueId.HasValue) return 0;

        var league = await _unitOfWork.Leagues.GetAsync(quiniela.LeagueId.Value);
        if (league is null) return 0;

        if (!league.UsesEspn) return 0;

        if (string.IsNullOrWhiteSpace(league.KnockoutFormatCode))
        {
            _logger.LogWarning("[QuinielaReminder] La liga {0} de la quiniela '{1}' no tiene KnockoutFormatCode: no se anuncia Pick'em.",
                league.Id, quiniela.Name);
            return 0;
        }

        var announcement = BuildAnnouncementCopy(league.KnockoutFormatCode, quiniela.Name);
        if (announcement is null) return 0;

        // Solo aplica si todas las jornadas regulares (<= WeeksCount de la liga) ya están SCORED.
        // El llamador ya garantiza que la liga de la temporada es de proveedor ESPN (SPEC-028).
        var regularWeeks = weeks.Where(w => w.WeekNumber <= league.WeeksCount).ToList();
        bool isRegularSeasonFinished = regularWeeks.Count > 0 && regularWeeks.All(w => string.Equals(w.Status, "SCORED", StringComparison.OrdinalIgnoreCase));
        if (!isRegularSeasonFinished) return 0;

        // Misma condición de disponibilidad que GetOverview: el campo debe estar sembrado antes de anunciar.
        var strategy = _strategyResolver.For(league);
        if (strategy is null) return 0;

        var nodes = await _unitOfWork.Liguilla.GetNodesBySeasonAsync(seasonId, ct);
        if (!strategy.IsFieldReady(nodes, true)) return 0;

        // Idempotencia: Verificar si ya se envió el anuncio de Liguilla para esta quiniela
        var alreadySent = await _unitOfWork.PushNotificationLogs.HasLiguillaAnnouncementBeenSentAsync(quiniela.Id, ct);
        if (alreadySent) return 0;

        var (title, message) = announcement.Value;

        // SPEC-030: broadcast de Liguilla; el mensaje ya trae el nombre real (sin token {quinielas}).
        var summary = await _dispatcher.DispatchBroadcastAsync(new NotificationBroadcast(
            new[] { quiniela.Id },
            new NotificationContent(
                NotificationCategories.WeekOpen,
                $"WEEK_OPEN:liguilla:q{quiniela.Id}",
                title,
                message,
                "/liguilla",
                new { type = "liguilla_opened", quinielaId = quiniela.Id })), ct);

        var delivered = summary.PushesDelivered;

        await _unitOfWork.PushNotificationLogs.InsertAsync(new PushNotificationLog
        {
            NotificationType = "LIGUILLA_ANNOUNCED",
            // WeekId tiene FK a Weeks: con 0 el INSERT falla y el aviso se reenviaría en cada ciclo. Se ancla a la última jornada regular.
            WeekId = regularWeeks.OrderByDescending(w => w.WeekNumber).First().Id,
            QuinielaId = quiniela.Id,
            UserId = null,
            DateLocal = todayDateStr,
            Title = title,
            Message = message,
            DeliveredCount = delivered,
            SentAtUtc = nowUtc,
            Active = true
        });

        _logger.LogInformation("[QuinielaReminder] Notificación de apertura de Pick'em Liguilla enviada para Quiniela '{0}' ({1} entregados).",
            quiniela.Name, delivered);

        return 1;
    }

    /// <summary>
    /// SPEC-027: textos del anuncio del lunes según el formato de eliminatoria de la liga.
    /// Devuelve null cuando el formato no tiene Pick'em asociado.
    /// </summary>
    private static (string Title, string Message)? BuildAnnouncementCopy(string knockoutFormatCode, string quinielaName)
    {
        return knockoutFormatCode switch
        {
            KnockoutFormatCodes.FmfLiguilla => (
                FmfLiguillaTitle,
                string.Format(CultureInfo.InvariantCulture, FmfLiguillaMessageTemplate, quinielaName)),
            KnockoutFormatCodes.NhlBestOf7 => (
                PlayoffsTitle,
                string.Format(CultureInfo.InvariantCulture, PlayoffsMessageTemplate, quinielaName)),
            KnockoutFormatCodes.NflReseededSingleGame => (
                PlayoffsTitle,
                string.Format(CultureInfo.InvariantCulture, PlayoffsMessageTemplate, quinielaName)),
            KnockoutFormatCodes.UefaTwoLeg => (
                OctavosDeFinalTitle,
                string.Format(CultureInfo.InvariantCulture, OctavosDeFinalMessageTemplate, quinielaName)),
            _ => null
        };
    }

    private async Task<int> ProcessIncompletePicksReminderAsync(
        Quiniela quiniela,
        List<Week> weeks,
        string todayDateStr,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var sentCount = 0;
        // Solo aplica a semanas PUBLISHED que aún no han arrancado
        var publishedWeeks = weeks
            .Where(w => w.Status == "PUBLISHED" && (!w.FirstGameUtc.HasValue || nowUtc < w.FirstGameUtc.Value))
            .OrderBy(w => w.WeekNumber)
            .ToList();

        foreach (var week in publishedWeeks)
        {
            var matches = (await _unitOfWork.Matches.GetByWeekIdAsync(week.Id)).ToList();
            if (matches.Count == 0) continue;

            var members = (await _unitOfWork.QuinielaMembers.GetMembersAsync(quiniela.Id)).Where(m => m.Active).ToList();
            var allPicks = (await _unitOfWork.Picks.GetAllPicksForWeekAsync(quiniela.Id, week.Id)).ToList();
            var picksByMember = allPicks.GroupBy(p => p.MemberId).ToDictionary(g => g.Key, g => g.Count());

            foreach (var member in members)
            {
                var userPicks = picksByMember.GetValueOrDefault(member.Id, 0);
                if (userPicks >= matches.Count)
                {
                    // Ya llenó todos sus picks, no lo molestamos
                    continue;
                }

                var alreadySentToday = await _unitOfWork.PushNotificationLogs.HasNotificationBeenSentTodayAsync(
                    "INCOMPLETE_PICKS_REMINDER",
                    week.Id,
                    quiniela.Id,
                    member.UserId,
                    todayDateStr,
                    ct);

                if (alreadySentToday) continue;

                var missingCount = matches.Count - userPicks;
                var missingDesc = userPicks == 0 ? "todos tus pronósticos" : $"{missingCount} pronóstico(s)";

                var content = new NotificationContent(
                    NotificationCategories.Deadline,
                    // SPEC-030 (defecto 1): la clave lleva la quiniela para que el aviso crítico de una
                    // quiniela no consuma el de otra (mismo usuario, varias quinielas, misma jornada).
                    $"DEADLINE_INCOMPLETE:w{week.Id}:{todayDateStr}:q{quiniela.Id}",
                    $"⏰ ¡Completa tu quiniela!",
                    $"Tienes {missingDesc} pendientes para {week.DisplayNameWithArticle} ({userPicks}/{matches.Count}) en {quiniela.Name}. ¡No dejes que se autollenen al azar!",
                    $"/fixtures?weekId={week.Id}",
                    new
                    {
                        type = "incomplete_picks_reminder",
                        weekId = week.Id,
                        weekNumber = week.WeekNumber,
                        quinielaId = quiniela.Id,
                        userPicks,
                        totalMatches = matches.Count
                    });

                var summary = await _dispatcher.DispatchToUserAsync(new NotificationRequest(member.UserId, quiniela.Id, content), ct);
                var delivered = summary.PushesDelivered;

                await _unitOfWork.PushNotificationLogs.InsertAsync(new PushNotificationLog
                {
                    NotificationType = "INCOMPLETE_PICKS_REMINDER",
                    WeekId = week.Id,
                    QuinielaId = quiniela.Id,
                    UserId = member.UserId,
                    DateLocal = todayDateStr,
                    Title = content.Title,
                    Message = content.Message,
                    DeliveredCount = delivered,
                    SentAtUtc = nowUtc,
                    Active = true
                });

                _logger.LogInformation("[QuinielaReminder] Recordatorio de picks incompletos enviado a Usuario ID={0} ({1}/{2} picks) en Quiniela '{3}'.",
                    member.UserId, userPicks, matches.Count, quiniela.Name);

                sentCount++;
            }
        }

        return sentCount;
    }

    /// <summary>
    /// REGLA 3 (parte 1): acumula los candidatos de cartelera (jornada, quiniela) con partidos HOY
    /// y sin cartelera enviada hoy, respetando la idempotencia de siempre por PushNotificationLogs.
    /// El despacho consolidado por día ocurre al final del ciclo.
    /// </summary>
    private async Task CollectMatchdayMorningRoundupAsync(
        Quiniela quiniela,
        List<Week> weeks,
        TimeZoneInfo tz,
        string todayDateStr,
        List<RoundupCandidate> candidates,
        CancellationToken ct)
    {
        // Aplica a jornadas abiertas (PUBLISHED) o en juego (LOCKED)
        var activeWeeks = weeks.Where(w => w.Status is "PUBLISHED" or "LOCKED").ToList();

        foreach (var week in activeWeeks)
        {
            var matches = (await _unitOfWork.Matches.GetByWeekIdAsync(week.Id)).ToList();
            if (!matches.Any()) continue;

            // Filtrar partidos que se juegan HOY en hora de México
            var matchesToday = matches.Where(m =>
            {
                var dtUtc = DateTime.SpecifyKind(m.DateUtc, DateTimeKind.Utc);
                var matchLocal = TimeZoneInfo.ConvertTimeFromUtc(dtUtc, tz);
                return matchLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == todayDateStr;
            }).OrderBy(m => m.DateUtc).ToList();

            if (!matchesToday.Any()) continue;

            // Verificar si ya se envió hoy el resumen matutino para esta jornada y quiniela
            var alreadySentToday = await _unitOfWork.PushNotificationLogs.HasNotificationBeenSentTodayAsync(
                "MATCHDAY_MORNING_ROUNDUP",
                week.Id,
                quiniela.Id,
                null,
                todayDateStr,
                ct);

            if (alreadySentToday) continue;

            candidates.Add(new RoundupCandidate(quiniela, week, matchesToday, await IsEsportsQuinielaAsync(quiniela)));
        }
    }

    /// <summary>
    /// REGLA 3 (parte 2): despacha UN broadcast de cartelera POR JORNADA (agrupando los candidatos por
    /// Week.Id). Cada grupo lleva solo los partidos de esa jornada y solo las quinielas de ese grupo, así
    /// que una quiniela de otra liga nunca recibe partidos ajenos. La GroupKey ROUNDUP:{fecha}:w{weekId}
    /// impide repetir la cartelera de esa jornada ese día. En modo On, un usuario multi-liga que ya recibió
    /// la cartelera de una jornada pasa su segundo aviso del día al resumen por la regla anti-ráfaga: es
    /// lo esperado. El log de idempotencia sigue siendo uno por (jornada, quiniela) y conserva el nombre real.
    /// </summary>
    private async Task<int> DispatchMatchdayMorningRoundupAsync(
        List<RoundupCandidate> candidates,
        TimeZoneInfo tz,
        string todayDateStr,
        DateTime nowUtc,
        CancellationToken ct)
    {
        if (candidates.Count == 0)
        {
            return 0;
        }

        var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);

        // Un broadcast por jornada: cada grupo lleva solo sus partidos y solo sus quinielas.
        var dispatched = 0;
        foreach (var weekGroup in candidates.GroupBy(c => c.Week.Id).OrderBy(g => g.Key))
        {
            var weekId = weekGroup.Key;
            var groupCandidates = weekGroup.ToList();

            // Título según las ligas del aviso: esports solo si TODAS son esports; si se mezclan, genérico.
            var allEsports = groupCandidates.All(c => c.IsEsports);
            var title = allEsports
                ? BuildEsportsRoundupTitle(localNow.DayOfWeek)
                : groupCandidates.Any(c => c.IsEsports)
                    ? "⚡ ¡Hoy hay partidos!"
                    : BuildFootballRoundupTitle(localNow.DayOfWeek);

            // Partidos de esta jornada, sin repetidos (dos quinielas de la misma liga comparten jornada), por hora.
            var matchById = new Dictionary<int, Match>();
            foreach (var candidate in groupCandidates)
            {
                foreach (var match in candidate.MatchesToday)
                {
                    matchById.TryAdd(match.Id, match);
                }
            }

            var matchesToday = matchById.Values.OrderBy(m => m.DateUtc).ToList();
            var matchSentence = BuildMatchSentence(matchesToday, tz);

            // SPEC-030: el token {quinielas} lo resuelve el dispatcher por usuario con sus quinielas de esta jornada.
            var content = new NotificationContent(
                NotificationCategories.Roundup,
                $"ROUNDUP:{todayDateStr}:w{weekId}",
                title,
                $"{matchSentence}. ¡Ponte cómodo y sigue la jornada en {{quinielas}}! 🍿",
                $"/fixtures?weekId={weekId}",
                new { type = "matchday_morning_roundup", weekIds = new[] { weekId }, matchCount = matchesToday.Count });

            var quinielaIds = groupCandidates.Select(c => c.Quiniela.Id).Distinct().ToList();
            DispatchSummary summary;
            try
            {
                summary = await _dispatcher.DispatchBroadcastAsync(new NotificationBroadcast(quinielaIds, content), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Una jornada fallida no bloquea a las demas; sin log de idempotencia, el siguiente ciclo la reintenta.
                _logger.LogError("[QuinielaReminder] Fallo el despacho de la Cartelera de la Jornada {0}: {1}", weekId, ex.Message);
                continue;
            }

            var delivered = summary.PushesDelivered;

            foreach (var candidate in groupCandidates)
            {
                await _unitOfWork.PushNotificationLogs.InsertAsync(new PushNotificationLog
                {
                    NotificationType = "MATCHDAY_MORNING_ROUNDUP",
                    WeekId = candidate.Week.Id,
                    QuinielaId = candidate.Quiniela.Id,
                    UserId = null,
                    DateLocal = todayDateStr,
                    Title = title,
                    Message = $"{matchSentence}. ¡Ponte cómodo y sigue la jornada en {candidate.Quiniela.Name}! 🍿",
                    DeliveredCount = delivered,
                    SentAtUtc = nowUtc,
                    Active = true
                });
            }

            _logger.LogInformation("[QuinielaReminder] Cartelera matutina de la Jornada {0} enviada en {1} quiniela(s) ({2} entregados).",
                weekId, quinielaIds.Count, delivered);
            dispatched += groupCandidates.Count;
        }

        return dispatched;
    }

    private static string BuildFootballRoundupTitle(DayOfWeek day) => day switch
    {
        DayOfWeek.Friday => "🍻 ¡Viernes botanero!",
        DayOfWeek.Saturday => "⚡ ¡Sábado de fútbol!",
        DayOfWeek.Sunday => "🔥 ¡Domingo de fútbol!",
        DayOfWeek.Monday => "⚽ ¡Lunes de partido!",
        _ => "💥 ¡Fútbol entre semana!"
    };

    private static string BuildEsportsRoundupTitle(DayOfWeek day) => day switch
    {
        DayOfWeek.Friday => "🍻 ¡Viernes botanero!",
        DayOfWeek.Saturday => "⚡ ¡Sábado de LoL!",
        DayOfWeek.Sunday => "🔥 ¡Domingo de LoL!",
        DayOfWeek.Monday => "🎮 ¡Lunes de series!",
        _ => "💥 ¡LoL entre semana!"
    };

    /// <summary>Indica si la liga de la quiniela es de esports (PandaScore: sin ESPN).</summary>
    private async Task<bool> IsEsportsQuinielaAsync(Quiniela quiniela)
    {
        if (!quiniela.LeagueId.HasValue) return false;
        var league = await _unitOfWork.Leagues.GetAsync(quiniela.LeagueId.Value);
        return league?.UsesEspn == false;
    }

    /// <summary>
    /// Frase de la cartelera: "Hoy juega A vs B (HH:mm)", "Hoy juegan A y B" o "Hoy juegan A, B y N más".
    /// Los nombres son los reales de los equipos (con abreviatura como respaldo).
    /// </summary>
    private static string BuildMatchSentence(IReadOnlyList<Match> matchesToday, TimeZoneInfo tz)
    {
        var matchSummaries = matchesToday.Select(m =>
        {
            var home = !string.IsNullOrWhiteSpace(m.HomeTeam?.Name) ? m.HomeTeam.Name : (m.HomeTeam?.Abbreviation ?? "Local");
            var away = !string.IsNullOrWhiteSpace(m.AwayTeam?.Name) ? m.AwayTeam.Name : (m.AwayTeam?.Abbreviation ?? "Visita");
            var matchLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(m.DateUtc, DateTimeKind.Utc), tz);
            return $"{home} vs {away} ({matchLocal.ToString("HH:mm", CultureInfo.InvariantCulture)})";
        }).ToList();

        if (matchesToday.Count == 1)
        {
            return $"Hoy juega {matchSummaries[0]}";
        }

        if (matchesToday.Count == 2)
        {
            return $"Hoy juegan {matchSummaries[0]} y {matchSummaries[1]}";
        }

        var topMatches = string.Join(", ", matchSummaries.Take(2));
        return $"Hoy juegan {topMatches} y {matchesToday.Count - 2} más";
    }

    private async Task<int> ProcessLastHourPicksReminderAsync(
        Quiniela quiniela,
        List<Week> weeks,
        string todayDateStr,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var sentCount = 0;
        // Solo aplica a semanas PUBLISHED
        var publishedWeeks = weeks.Where(w => w.Status == "PUBLISHED").OrderBy(w => w.WeekNumber).ToList();
        var isEsports = await IsEsportsQuinielaAsync(quiniela);

        foreach (var week in publishedWeeks)
        {
            var matches = (await _unitOfWork.Matches.GetByWeekIdAsync(week.Id)).OrderBy(m => m.DateUtc).ToList();
            if (matches.Count == 0) continue;

            var firstMatch = matches.First();
            var firstGameUtc = DateTime.SpecifyKind(week.FirstGameUtc ?? firstMatch.DateUtc, DateTimeKind.Utc);

            var timeUntilKickoff = firstGameUtc - nowUtc;
            // Ventana: Faltan entre 0 y 65 minutos para el inicio del primer juego
            if (timeUntilKickoff <= TimeSpan.Zero || timeUntilKickoff > TimeSpan.FromMinutes(65))
            {
                continue;
            }

            var members = (await _unitOfWork.QuinielaMembers.GetMembersAsync(quiniela.Id)).Where(m => m.Active).ToList();
            var allPicks = (await _unitOfWork.Picks.GetAllPicksForWeekAsync(quiniela.Id, week.Id)).ToList();
            var picksByMember = allPicks.GroupBy(p => p.MemberId).ToDictionary(g => g.Key, g => g.Count());

            var home = !string.IsNullOrWhiteSpace(firstMatch.HomeTeam?.Name) ? firstMatch.HomeTeam.Name : (firstMatch.HomeTeam?.Abbreviation ?? "Local");
            var away = !string.IsNullOrWhiteSpace(firstMatch.AwayTeam?.Name) ? firstMatch.AwayTeam.Name : (firstMatch.AwayTeam?.Abbreviation ?? "Visita");

            foreach (var member in members)
            {
                var userPicks = picksByMember.GetValueOrDefault(member.Id, 0);

                var alreadySent = await _unitOfWork.PushNotificationLogs.HasNotificationBeenSentTodayAsync(
                    "LAST_HOUR_PICKS_REMINDER",
                    week.Id,
                    quiniela.Id,
                    member.UserId,
                    todayDateStr,
                    ct);

                if (alreadySent) continue;

                string title;
                string message;

                if (userPicks < matches.Count)
                {
                    var missingCount = matches.Count - userPicks;
                    var missingDesc = userPicks == 0 ? "todos tus pronósticos" : $"{missingCount} pronóstico(s)";

                    title = isEsports ? "🚨 ¡1 hora para que arranque!" : "🚨 ¡1 hora para el silbatazo!";
                    message = $"Arranca {home} vs {away}. Tienes {missingDesc} sin responder en {quiniela.Name}. ¡Asegúralos antes de que se autollenen al azar!";
                }
                else
                {
                    title = isEsports ? "🍿 ¡1 hora para que arranque!" : "🍿 ¡1 hora para el silbatazo!";
                    message = isEsports
                        ? $"Arranca {home} vs {away}. ¡Tus pronósticos están listos en {quiniela.Name}! Ponte cómodo y sigue las series en vivo. 🎮"
                        : $"Arranca {home} vs {away}. ¡Tus pronósticos están listos en {quiniela.Name}! Ponte cómodo y sigue el partido en vivo. ⚽";
                }

                var content = new NotificationContent(
                    NotificationCategories.Deadline,
                    // SPEC-030 (defecto 1): la clave lleva la quiniela para que el aviso crítico de una
                    // quiniela no consuma el de otra (mismo usuario, varias quinielas, misma jornada).
                    $"DEADLINE_LASTHOUR:w{week.Id}:{todayDateStr}:q{quiniela.Id}",
                    title,
                    message,
                    $"/fixtures?weekId={week.Id}",
                    new
                    {
                        type = "last_hour_kickoff",
                        weekId = week.Id,
                        weekNumber = week.WeekNumber,
                        quinielaId = quiniela.Id,
                        userPicks,
                        totalMatches = matches.Count,
                        hasCompleted = userPicks >= matches.Count
                    });

                var summary = await _dispatcher.DispatchToUserAsync(new NotificationRequest(member.UserId, quiniela.Id, content), ct);
                var delivered = summary.PushesDelivered;

                await _unitOfWork.PushNotificationLogs.InsertAsync(new PushNotificationLog
                {
                    NotificationType = "LAST_HOUR_PICKS_REMINDER",
                    WeekId = week.Id,
                    QuinielaId = quiniela.Id,
                    UserId = member.UserId,
                    DateLocal = todayDateStr,
                    Title = content.Title,
                    Message = content.Message,
                    DeliveredCount = delivered,
                    SentAtUtc = nowUtc,
                    Active = true
                });

                _logger.LogInformation("[QuinielaReminder] Alerta de última hora enviada a Usuario ID={0} ({1}/{2} picks) en Quiniela '{3}' ({4} entregados).",
                    member.UserId, userPicks, matches.Count, quiniela.Name, delivered);

                sentCount++;
            }
        }

        return sentCount;
    }
}
