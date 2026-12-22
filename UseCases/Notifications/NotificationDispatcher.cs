using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Common;
using Domain.Common;
using Domain.Entities;
using DTO.Notifications;
using Interface.Persistence;
using Interface.UseCases;
using Microsoft.Extensions.Configuration;

namespace UseCases.Notifications;

/// <summary>
/// SPEC-030 (plan 2.5): unica puerta de politica de notificaciones. Todos los productores despachan
/// por aqui y este servicio decide, por usuario: enviar ya (SEND_NOW), diferir al resumen
/// (DEFER_TO_DIGEST) o dejar solo bandeja (INBOX_ONLY). El motor y el compositor son puros; este
/// servicio es el unico que toca repositorios.
/// Modo (config Notifications:Policy:Mode, sin distinguir mayusculas; ausente o no reconocido = Off):
/// - Off: delegacion exacta a IWebPushNotificationService, sin tocar bandeja ni repositorios de notificacion.
/// - Shadow: lo de Off y ademas deja rastro de la decision que habria tomado la politica (nunca condiciona el envio real).
/// - On: politica completa.
/// </summary>
public class NotificationDispatcher : INotificationDispatcher
{
    private const string ModeConfigKey = "Notifications:Policy:Mode";
    private const string QuinielasToken = "{quinielas}";
    private const string FallbackQuinielaName = "tu quiniela";

    // Maximos de las columnas de NotificationInboxItem: sin recortar, el INSERT falla y el aviso se repite en cada ciclo.
    private const int TitleMaxLength = 200;
    private const int MessageMaxLength = 500;
    private const int GroupKeyMaxLength = 120;
    private const int UrlMaxLength = 300;
    private const int QuinielaIdsCsvMaxLength = 400;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IWebPushNotificationService _webPush;
    private readonly IConfiguration _configuration;
    private readonly IAppLogger<NotificationDispatcher> _logger;
    private readonly Func<DateTime> _utcNow;

    /// <summary>
    /// El reloj entra como dependencia opcional al final para poder fijarlo en las pruebas; la DI
    /// no lo registra y entonces se usa DateTime.UtcNow.
    /// </summary>
    public NotificationDispatcher(
        IUnitOfWork unitOfWork,
        IWebPushNotificationService webPushService,
        IConfiguration configuration,
        IAppLogger<NotificationDispatcher> logger,
        Func<DateTime>? utcNow = null)
    {
        _unitOfWork = unitOfWork;
        _webPush = webPushService;
        _configuration = configuration;
        _logger = logger;
        _utcNow = utcNow ?? (static () => DateTime.UtcNow);
    }

    public async Task<DispatchSummary> DispatchToUserAsync(NotificationRequest request, CancellationToken ct = default)
    {
        var mode = CurrentMode();
        if (mode == DispatcherMode.Off)
        {
            return await DispatchToUserOffAsync(request, ct);
        }

        if (mode == DispatcherMode.Shadow)
        {
            // El envio real ocurre primero y exactamente como en Off; la sombra jamas lo condiciona.
            var summary = await DispatchToUserOffAsync(request, ct);

            // Igual que en DispatchBroadcastAsync: un fallo al registrar la sombra solo se loggea.
            try
            {
                var users = new Dictionary<int, List<int>> { [request.UserId] = new List<int> { request.QuinielaId } };
                var inserted = await RunShadowAsync(request.Content, users, consolidateNames: true, ct);
                if (inserted > 0)
                {
                    await _unitOfWork.Save(ct);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "[Notifications] No se pudo guardar la sombra del envio personal al usuario {0} para {1}: {2}",
                    request.UserId, request.Content.GroupKey, ex.Message);
            }

            return summary;
        }

        // On: un solo usuario con una sola quiniela.
        var onUsers = new Dictionary<int, List<int>> { [request.UserId] = new List<int> { request.QuinielaId } };
        return await DispatchOnAsync(request.Content, onUsers, consolidateNames: true, ct);
    }

    public async Task<DispatchSummary> DispatchBroadcastAsync(NotificationBroadcast broadcast, CancellationToken ct = default)
    {
        var mode = CurrentMode();
        if (mode == DispatcherMode.Off)
        {
            return await DispatchBroadcastOffAsync(broadcast, ct);
        }

        if (mode == DispatcherMode.Shadow)
        {
            // 1) El envio real ocurre exactamente como en Off (una vez por quiniela).
            var summary = await DispatchBroadcastOffAsync(broadcast, ct);

            // 2) Ademas se evalua la politica por usuario para dejar rastro; un fallo de la sombra
            //    solo se registra y nunca rompe ni cambia el envio real.
            var users = new Dictionary<int, List<int>>();
            try
            {
                users = await CollectActiveMembersByUserAsync(broadcast.QuinielaIds);
                var inserted = await RunShadowAsync(broadcast.Content, users, broadcast.ConsolidateNames, ct);
                if (inserted > 0)
                {
                    await _unitOfWork.Save(ct);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "[Notifications] No se pudo registrar la sombra del despacho {0}: {1}",
                    broadcast.Content.GroupKey, ex.Message);
            }

            return summary with { UsersTargeted = users.Count };
        }

        // On: politica completa por usuario.
        var members = await CollectActiveMembersByUserAsync(broadcast.QuinielaIds);
        return await DispatchOnAsync(broadcast.Content, members, broadcast.ConsolidateNames, ct);
    }

    /// <summary>
    /// SPEC-030 (spec 3.6): envia el resumen de cada usuario al que le toca. Solo en modo On;
    /// en Off/Shadow no se toca nada. Los pendientes nunca se descartan: si no toca enviar, se quedan.
    /// </summary>
    public async Task<int> FlushDigestsAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        if (CurrentMode() != DispatcherMode.On)
        {
            return 0;
        }

        var tz = QuinielaReminderApplication.GetMexicoTimeZone();
        var localNow = ToLocal(nowUtc, tz);
        var dateLocal = ToDateLocal(nowUtc, tz);
        var localMinute = (int)localNow.TimeOfDay.TotalMinutes;

        var userIds = await _unitOfWork.NotificationInbox.GetUserIdsWithPendingDigestAsync(ct);
        var usersSent = 0;

        foreach (var userId in userIds)
        {
            var pending = await _unitOfWork.NotificationInbox.GetPendingDigestAsync(userId, ct);
            if (pending.Count == 0)
            {
                continue;
            }

            var preference = await _unitOfWork.NotificationPreferences.GetByUserIdAsync(userId, ct)
                ?? NotificationPolicyEngine.DefaultPreference();

            var settings = (await _unitOfWork.QuinielaNotificationSettings.GetByUserIdAsync(userId, ct)).ToList();
            var subscriptions = await _unitOfWork.PushSubscriptions.GetActiveSubscriptionsByUserAsync(userId);
            var hasActiveSubscription = subscriptions?.Any() == true;
            var pushedToday = await _unitOfWork.NotificationInbox.CountPushedTodayAsync(userId, dateLocal, ct);

            // Reevaluacion antes de enviar (spec 3.6): el mundo pudo cambiar desde que el item se
            // difirio. El motor decide de nuevo por item; lo que hoy seria INBOX_ONLY (preset
            // SILENT, quiniela MUTED, o ESSENTIAL con categoria no critica) ya no sale como push:
            // pasa a bandeja con su razon, reutilizando las reglas del motor sin duplicarlas.
            var suppressed = new List<NotificationInboxItem>();
            var remaining = new List<NotificationInboxItem>();
            foreach (var item in pending)
            {
                var decision = NotificationPolicyEngine.Decide(new PolicyInput(
                    item.Category,
                    IsCritical: item.Category == NotificationCategories.Deadline,
                    Preference: preference,
                    QuinielaLevel: ResolveItemQuinielaLevel(settings, item),
                    HasActiveSubscription: hasActiveSubscription,
                    NowUtc: nowUtc,
                    Tz: tz,
                    PushedTodayCount: pushedToday,
                    // La rafaga no aplica al resumen: el flush emite UN push por usuario.
                    LastPushedSameCategoryUtc: null));

                if (decision.Decision == NotificationDecisions.InboxOnly)
                {
                    await MarkPendingAsync(
                        new[] { item }, NotificationPushStates.InboxOnly, decision.Reason, pushedUtc: null);
                    suppressed.Add(item);
                }
                else
                {
                    remaining.Add(item);
                }
            }

            // Al reevaluar pudieron caerse todos: nada que resumir.
            if (remaining.Count == 0)
            {
                if (suppressed.Count > 0)
                {
                    await _unitOfWork.Save(ct);
                }

                continue;
            }

            // El resumen respeta descanso y tope: se pospone, nunca se descarta.
            if (NotificationPolicyEngine.IsInQuietHours(preference, nowUtc, tz) ||
                pushedToday >= preference.DailyCap)
            {
                if (suppressed.Count > 0)
                {
                    await _unitOfWork.Save(ct);
                }

                continue;
            }

            var oldestCreatedUtc = remaining.Min(item => item.CreatedUtc);

            // (a) El pendiente mas antiguo alcanzo la ventana del resumen (borde: 90 exactos si envia).
            var dueByWindow = nowUtc - oldestCreatedUtc >= TimeSpan.FromMinutes(NotificationPolicyEngine.DigestWindowMinutes);

            // (b) Paso la hora de resumen diario del usuario y lo pendiente nacio antes de ese instante de hoy.
            var digestInstantLocal = localNow.Date.AddMinutes(preference.DigestHourMinute);
            var dueByHour = localMinute >= preference.DigestHourMinute
                && ToLocal(oldestCreatedUtc, tz) < digestInstantLocal;

            // (c) Termino el descanso y quedo algo pendiente creado durante ese descanso.
            var dueByQuietEnd = remaining.Any(item => NotificationPolicyEngine.IsInQuietHours(preference, item.CreatedUtc, tz));

            if (!dueByWindow && !dueByHour && !dueByQuietEnd)
            {
                if (suppressed.Count > 0)
                {
                    await _unitOfWork.Save(ct);
                }

                continue;
            }

            var names = await LoadQuinielaNamesForItemsAsync(remaining);
            var payload = DigestComposer.Compose(remaining, names);
            if (payload is null)
            {
                if (suppressed.Count > 0)
                {
                    await _unitOfWork.Save(ct);
                }

                continue;
            }

            var delivered = await _webPush.SendNotificationToUserAsync(userId, payload, ct);
            if (delivered > 0)
            {
                await MarkPendingAsync(remaining, NotificationPushStates.DigestSent, reason: null, pushedUtc: nowUtc);
                // Un solo Save por usuario procesado: tambien persiste lo que quedo en bandeja.
                await _unitOfWork.Save(ct);
                usersSent++;
                _logger.LogInformation(
                    "[Notifications] Resumen de {0} items enviado a usuario {1} ({2} entregados).",
                    remaining.Count, userId, delivered);
            }
            else
            {
                // Sin dispositivos: los pendientes quedan visibles solo en bandeja (nunca se descartan).
                await MarkPendingAsync(
                    remaining, NotificationPushStates.InboxOnly, NotificationDecisionReasons.NoSubscription, pushedUtc: null);
                await _unitOfWork.Save(ct);
                _logger.LogInformation(
                    "[Notifications] Resumen sin dispositivos para usuario {0}: {1} items pasan a INBOX_ONLY.",
                    userId, remaining.Count);
            }
        }

        return usersSent;
    }

    // ---------------------------------------------------------------- Modo

    private enum DispatcherMode
    {
        Off,
        Shadow,
        On
    }

    /// <summary>Clave ausente o valor no reconocido = Off (falla cerrado al comportamiento actual).</summary>
    private DispatcherMode CurrentMode()
    {
        var configured = _configuration[ModeConfigKey];
        if (string.IsNullOrWhiteSpace(configured))
        {
            return DispatcherMode.Off;
        }

        return configured.Trim().ToLowerInvariant() switch
        {
            "on" => DispatcherMode.On,
            "shadow" => DispatcherMode.Shadow,
            _ => DispatcherMode.Off
        };
    }

    // ---------------------------------------------------------------- Off (delegacion exacta)

    /// <summary>Off personal: tal cual como hoy, un push al usuario y sin tocar la bandeja.</summary>
    private async Task<DispatchSummary> DispatchToUserOffAsync(NotificationRequest request, CancellationToken ct)
    {
        var content = request.Content;
        var message = await ReplaceTokenWithQuinielaNameAsync(content.Message, request.QuinielaId);
        var payload = BuildOffPayload(content, message);

        var delivered = await _webPush.SendNotificationToUserAsync(request.UserId, payload, ct);
        return new DispatchSummary(1, delivered > 0 ? 1 : 0, 0, 0, delivered);
    }

    /// <summary>Off broadcast: una vez por quiniela (comportamiento actual), sin tocar la bandeja.</summary>
    private async Task<DispatchSummary> DispatchBroadcastOffAsync(NotificationBroadcast broadcast, CancellationToken ct)
    {
        var sentNow = 0;
        var deliveredTotal = 0;

        foreach (var quinielaId in broadcast.QuinielaIds)
        {
            var message = await ReplaceTokenWithQuinielaNameAsync(broadcast.Content.Message, quinielaId);
            var payload = BuildOffPayload(broadcast.Content, message);

            var delivered = await _webPush.SendNotificationToQuinielaAsync(quinielaId, payload, ct);
            deliveredTotal += delivered;
            if (delivered > 0)
            {
                sentNow++;
            }
        }

        // En Off no se consultan los miembros: no se sabe a cuantos usuarios llego.
        return new DispatchSummary(0, sentNow, 0, 0, deliveredTotal);
    }

    /// <summary>Payload identico al que arman hoy los productores (sin Tag: no existe en el comportamiento actual).</summary>
    private static PushNotificationPayload BuildOffPayload(NotificationContent content, string message) =>
        new(content.Title, message, content.Url) { Data = content.Data };

    /// <summary>Sustituye {quinielas} por el nombre de esa quiniela; si el mensaje no usa el token, no cambia.</summary>
    private async Task<string> ReplaceTokenWithQuinielaNameAsync(string message, int quinielaId)
    {
        if (!message.Contains(QuinielasToken))
        {
            return message;
        }

        var name = await GetQuinielaNameAsync(quinielaId);
        return string.IsNullOrEmpty(name) ? message : message.Replace(QuinielasToken, name);
    }

    // ---------------------------------------------------------------- On (politica completa)

    /// <summary>
    /// Politica completa por usuario: consolidacion por GroupKey, nivel de quiniela, preferencias,
    /// suscripcion, tope y rafaga. Un solo push por usuario (nunca por quiniela) y un Save por despacho.
    /// </summary>
    private async Task<DispatchSummary> DispatchOnAsync(
        NotificationContent content,
        Dictionary<int, List<int>> users,
        bool consolidateNames,
        CancellationToken ct)
    {
        if (users.Count == 0)
        {
            return new DispatchSummary(0, 0, 0, 0, 0);
        }

        var nowUtc = _utcNow();
        var tz = QuinielaReminderApplication.GetMexicoTimeZone();
        var dateLocal = ToDateLocal(nowUtc, tz);
        var userIds = users.Keys.ToList();

        // Una sola llamada por despacho (plan 4): preferencias y niveles por lote, no por usuario.
        var preferences = (await _unitOfWork.NotificationPreferences.GetByUserIdsAsync(userIds, ct)).ToList();
        var settings = (await _unitOfWork.QuinielaNotificationSettings.GetByUserIdsAsync(userIds, ct)).ToList();
        var preferenceByUser = preferences.ToDictionary(p => p.UserId);
        var settingsByUser = settings
            .GroupBy(s => s.UserId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<QuinielaNotificationSetting>)group.ToList());

        // Nombres de quiniela: solo se consultan si el mensaje usa el token, una vez por quiniela.
        var quinielaNames = content.Message.Contains(QuinielasToken)
            ? await LoadQuinielaNamesAsync(users.Values.SelectMany(ids => ids).Distinct())
            : new Dictionary<int, string>();

        var sentNow = 0;
        var deferred = 0;
        var inboxOnly = 0;
        var deliveredTotal = 0;
        var inserted = 0;

        foreach (var (userId, userQuinielaIds) in users)
        {
            NotificationPreference? preference = preferenceByUser.TryGetValue(userId, out var row) ? row : null;
            var userSettings = settingsByUser.TryGetValue(userId, out var levelRows) ? levelRows : Array.Empty<QuinielaNotificationSetting>();

            var evaluation = await EvaluateUserAsync(
                userId, userQuinielaIds, content, preference, userSettings,
                quinielaNames, consolidateNames, nowUtc, tz, dateLocal, ct);
            if (evaluation is null)
            {
                // Ya notificado para este GroupKey: se omite sin insertar nada.
                continue;
            }

            switch (evaluation.Decision.Decision)
            {
                case NotificationDecisions.SendNow:
                    var payload = new PushNotificationPayload(content.Title, evaluation.Message, content.Url)
                    {
                        Data = content.Data,
                        Tag = content.GroupKey
                    };

                    var delivered = await _webPush.SendNotificationToUserAsync(userId, payload, ct);
                    if (delivered > 0)
                    {
                        sentNow++;
                        deliveredTotal += delivered;
                        await InsertInboxAsync(
                            userId, content, evaluation, NotificationPushStates.Sent,
                            evaluation.Decision.Reason, nowUtc, dateLocal, pushedUtc: nowUtc);
                    }
                    else
                    {
                        // 0 dispositivos entregados: no cuenta como enviado; queda visible en bandeja.
                        inboxOnly++;
                        await InsertInboxAsync(
                            userId, content, evaluation, NotificationPushStates.InboxOnly,
                            NotificationDecisionReasons.NoSubscription, nowUtc, dateLocal, pushedUtc: null);
                    }

                    inserted++;
                    break;

                case NotificationDecisions.DeferToDigest:
                    deferred++;
                    await InsertInboxAsync(
                        userId, content, evaluation, NotificationPushStates.PendingDigest,
                        evaluation.Decision.Reason, nowUtc, dateLocal, pushedUtc: null);
                    inserted++;
                    break;

                default:
                    inboxOnly++;
                    await InsertInboxAsync(
                        userId, content, evaluation, NotificationPushStates.InboxOnly,
                        evaluation.Decision.Reason, nowUtc, dateLocal, pushedUtc: null);
                    inserted++;
                    break;
            }
        }

        if (inserted > 0)
        {
            await _unitOfWork.Save(ct);
        }

        _logger.LogInformation(
            "[Notifications] Dispatch {0} (On): usuarios={1} enviados={2} diferidos={3} bandeja={4} entregados={5}.",
            content.GroupKey, userIds.Count, sentNow, deferred, inboxOnly, deliveredTotal);

        return new DispatchSummary(userIds.Count, sentNow, deferred, inboxOnly, deliveredTotal);
    }

    /// <summary>
    /// Evaluacion comun por usuario (On y Shadow): consolidacion por GroupKey, nivel de la(s)
    /// quiniela(s) del despacho, mensaje con nombres, suscripcion, tope del dia y rafaga. Devuelve
    /// null cuando el usuario ya fue notificado para este GroupKey (se omite sin insertar nada).
    /// </summary>
    private async Task<UserEvaluation?> EvaluateUserAsync(
        int userId,
        IReadOnlyList<int> userQuinielaIds,
        NotificationContent content,
        NotificationPreference? preference,
        IReadOnlyList<QuinielaNotificationSetting> userSettings,
        IReadOnlyDictionary<int, string> quinielaNames,
        bool consolidateNames,
        DateTime nowUtc,
        TimeZoneInfo tz,
        string dateLocal,
        CancellationToken ct)
    {
        // Consolidacion por GroupKey: evita duplicar week_opened + week_published para la misma jornada.
        if (await _unitOfWork.NotificationInbox.ExistsGroupAsync(userId, Truncate(content.GroupKey, GroupKeyMaxLength), ct))
        {
            return null;
        }

        var quinielaLevel = ResolveQuinielaLevel(userSettings, userQuinielaIds);
        var message = ApplyQuinielaNames(content.Message, consolidateNames, userQuinielaIds, userSettings, quinielaNames);

        var subscriptions = await _unitOfWork.PushSubscriptions.GetActiveSubscriptionsByUserAsync(userId);
        var hasActiveSubscription = subscriptions?.Any() == true;

        var pushedToday = await _unitOfWork.NotificationInbox.CountPushedTodayAsync(userId, dateLocal, ct);
        var lastPushedSameCategory = await _unitOfWork.NotificationInbox.GetLastPushedUtcAsync(userId, content.Category, ct);

        var decision = NotificationPolicyEngine.Decide(new PolicyInput(
            content.Category,
            IsCritical: content.Category == NotificationCategories.Deadline,
            Preference: preference,
            QuinielaLevel: quinielaLevel,
            HasActiveSubscription: hasActiveSubscription,
            NowUtc: nowUtc,
            Tz: tz,
            PushedTodayCount: pushedToday,
            LastPushedSameCategoryUtc: lastPushedSameCategory));

        return new UserEvaluation(userId, decision, message, quinielaLevel, userQuinielaIds);
    }

    // ---------------------------------------------------------------- Shadow

    /// <summary>
    /// Rastro de sombra: por cada usuario destinatario calcula la decision del motor, guarda un item
    /// de bandeja con PushState=SENT (lo que de verdad paso) y DecisionReason = lo que el motor habria
    /// dicho, y registra el log SHADOW. Un fallo de la sombra solo se loggea: nunca rompe nada.
    /// </summary>
    private async Task<int> RunShadowAsync(
        NotificationContent content,
        Dictionary<int, List<int>> users,
        bool consolidateNames,
        CancellationToken ct)
    {
        if (users.Count == 0)
        {
            return 0;
        }

        try
        {
            var nowUtc = _utcNow();
            var tz = QuinielaReminderApplication.GetMexicoTimeZone();
            var dateLocal = ToDateLocal(nowUtc, tz);
            var userIds = users.Keys.ToList();

            // Mismas llamadas por lote que en On: una sola por despacho.
            var preferences = (await _unitOfWork.NotificationPreferences.GetByUserIdsAsync(userIds, ct)).ToList();
            var settings = (await _unitOfWork.QuinielaNotificationSettings.GetByUserIdsAsync(userIds, ct)).ToList();
            var preferenceByUser = preferences.ToDictionary(p => p.UserId);
            var settingsByUser = settings
                .GroupBy(s => s.UserId)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<QuinielaNotificationSetting>)group.ToList());

            var quinielaNames = content.Message.Contains(QuinielasToken)
                ? await LoadQuinielaNamesAsync(users.Values.SelectMany(ids => ids).Distinct())
                : new Dictionary<int, string>();

            var inserted = 0;
            foreach (var (userId, userQuinielaIds) in users)
            {
                try
                {
                    NotificationPreference? preference = preferenceByUser.TryGetValue(userId, out var row) ? row : null;
                    var userSettings = settingsByUser.TryGetValue(userId, out var levelRows)
                        ? levelRows
                        : Array.Empty<QuinielaNotificationSetting>();

                    var evaluation = await EvaluateUserAsync(
                        userId, userQuinielaIds, content, preference, userSettings,
                        quinielaNames, consolidateNames, nowUtc, tz, dateLocal, ct);
                    if (evaluation is null)
                    {
                        // Consolidado para este GroupKey: la sombra no inserta nada (igual que On).
                        continue;
                    }

                    await InsertInboxAsync(
                        userId, content, evaluation, NotificationPushStates.Sent,
                        evaluation.Decision.Reason, nowUtc, dateLocal, pushedUtc: nowUtc);
                    inserted++;

                    _logger.LogInformation(
                        "[Notifications] SHADOW would={0} reason={1} user={2} category={3}",
                        evaluation.Decision.Decision, evaluation.Decision.Reason, userId, content.Category);
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        "[Notifications] No se pudo registrar la sombra del usuario {0} para {1}: {2}",
                        userId, content.GroupKey, ex.Message);
                }
            }

            return inserted;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "[Notifications] No se pudo evaluar la sombra del despacho {0}: {1}",
                content.GroupKey, ex.Message);
            return 0;
        }
    }

    // ---------------------------------------------------------------- Bandeja

    /// <summary>Inserta el item de bandeja. Toda notificacion deja rastro, se haya empujado o no.</summary>
    private async Task InsertInboxAsync(
        int userId,
        NotificationContent content,
        UserEvaluation evaluation,
        string pushState,
        string reason,
        DateTime nowUtc,
        string dateLocal,
        DateTime? pushedUtc)
    {
        var item = new NotificationInboxItem
        {
            UserId = userId,
            Category = content.Category,
            GroupKey = Truncate(content.GroupKey, GroupKeyMaxLength),
            QuinielaId = evaluation.QuinielaIds.Count == 1 ? evaluation.QuinielaIds[0] : null,
            QuinielaIdsCsv = TruncateCsv(string.Join(",", evaluation.QuinielaIds), QuinielaIdsCsvMaxLength),
            Title = Truncate(content.Title, TitleMaxLength),
            Message = Truncate(evaluation.Message, MessageMaxLength),
            Url = TruncateOrNull(content.Url, UrlMaxLength),
            DataJson = content.Data is null ? null : JsonSerializer.Serialize(content.Data),
            PushState = pushState,
            DecisionReason = reason,
            CreatedUtc = nowUtc,
            PushedUtc = pushedUtc,
            DateLocal = dateLocal,
            Active = true
        };

        await _unitOfWork.NotificationInbox.InsertAsync(item);
    }

    /// <summary>
    /// Recorta un texto al maximo de la columna. Si el corte cae a la mitad de un par sustituto (emoji),
    /// se corta un caracter antes: PostgreSQL rechaza un sustituto suelto.
    /// </summary>
    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        var cut = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return value[..cut];
    }

    /// <summary>Recorta un texto opcional al maximo de la columna. Null se conserva.</summary>
    private static string? TruncateOrNull(string? value, int maxLength) =>
        value is null ? null : Truncate(value, maxLength);

    /// <summary>Recorta una lista CSV de ids sin partir ningun id: corta en la ultima coma que cabe.</summary>
    private static string TruncateCsv(string csv, int maxLength)
    {
        if (csv.Length <= maxLength)
        {
            return csv;
        }

        var lastComma = csv.LastIndexOf(',', maxLength);
        return lastComma < 0 ? string.Empty : csv[..lastComma];
    }

    /// <summary>
    /// Marca los pendientes tras el resumen. GenericRepository.UpdateAsync copia la fila completa,
    /// asi que se releen por id antes de tocarlos. Con reason null se conserva la razon original.
    /// </summary>
    private async Task MarkPendingAsync(IReadOnlyList<NotificationInboxItem> pending, string pushState, string? reason, DateTime? pushedUtc)
    {
        foreach (var item in pending)
        {
            var fresh = await _unitOfWork.NotificationInbox.GetAsync(item.Id) ?? item;
            fresh.PushState = pushState;
            if (reason is not null)
            {
                fresh.DecisionReason = reason;
            }

            fresh.PushedUtc = pushedUtc;
            await _unitOfWork.NotificationInbox.UpdateAsync(fresh);
        }
    }

    // ---------------------------------------------------------------- Nombres y niveles de quiniela

    /// <summary>Miembros activos agrupados por usuario; cada usuario acumula sus quinielas del despacho sin duplicados.</summary>
    private async Task<Dictionary<int, List<int>>> CollectActiveMembersByUserAsync(IReadOnlyList<int> quinielaIds)
    {
        var users = new Dictionary<int, List<int>>();
        foreach (var quinielaId in quinielaIds)
        {
            var members = await _unitOfWork.QuinielaMembers.GetMembersAsync(quinielaId);
            foreach (var member in members ?? Enumerable.Empty<QuinielaMember>())
            {
                if (!member.Active)
                {
                    continue;
                }

                if (!users.TryGetValue(member.UserId, out var userQuinielas))
                {
                    userQuinielas = new List<int>();
                    users[member.UserId] = userQuinielas;
                }

                if (!userQuinielas.Contains(quinielaId))
                {
                    userQuinielas.Add(quinielaId);
                }
            }
        }

        return users;
    }

    /// <summary>
    /// Nivel del usuario para las quinielas de este despacho: el MAS ALTO (ALL &gt; ESSENTIAL &gt; MUTED).
    /// Una quiniela sin fila cuenta como ALL, asi que el nivel solo baja si TODAS estan silenciadas.
    /// </summary>
    private static string ResolveQuinielaLevel(IReadOnlyList<QuinielaNotificationSetting> userSettings, IReadOnlyList<int> userQuinielaIds)
    {
        var levelByQuiniela = userSettings
            .Where(s => userQuinielaIds.Contains(s.QuinielaId))
            .GroupBy(s => s.QuinielaId)
            .ToDictionary(group => group.Key, group => group.First().Level);

        var levels = userQuinielaIds
            .Select(id => levelByQuiniela.TryGetValue(id, out var level) ? level : QuinielaNotificationLevels.All)
            .ToList();

        if (levels.Any(level => level == QuinielaNotificationLevels.All))
        {
            return QuinielaNotificationLevels.All;
        }

        return levels.Any(level => level == QuinielaNotificationLevels.Essential)
            ? QuinielaNotificationLevels.Essential
            : QuinielaNotificationLevels.Muted;
    }

    /// <summary>
    /// Nivel de quiniela de un item de bandeja al reevaluar el resumen: la quiniela propia, las
    /// consolidadas en QuinielaIdsCsv o ALL cuando el item no es de una quiniela concreta (el
    /// nivel solo baja si la quiniela implicada lo pide, jamas por defecto).
    /// </summary>
    private static string ResolveItemQuinielaLevel(
        IReadOnlyList<QuinielaNotificationSetting> settings,
        NotificationInboxItem item)
    {
        var quinielaIds = new List<int>();
        if (item.QuinielaId is { } quinielaId)
        {
            quinielaIds.Add(quinielaId);
        }
        else if (!string.IsNullOrWhiteSpace(item.QuinielaIdsCsv))
        {
            foreach (var part in item.QuinielaIdsCsv.Split(
                ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out var id))
                {
                    quinielaIds.Add(id);
                }
            }
        }

        return quinielaIds.Count == 0
            ? QuinielaNotificationLevels.All
            : ResolveQuinielaLevel(settings, quinielaIds);
    }

    /// <summary>
    /// Sustituye {quinielas} por los nombres de las quinielas del usuario: "A", "A y B" o "A, B y N mas"
    /// (hasta 2 nombres). Las quinielas MUTED no se nombran. Sin consolidar: solo el nombre de la primera.
    /// Si el mensaje no contiene el token, no cambia.
    /// </summary>
    private static string ApplyQuinielaNames(
        string message,
        bool consolidateNames,
        IReadOnlyList<int> userQuinielaIds,
        IReadOnlyList<QuinielaNotificationSetting> userSettings,
        IReadOnlyDictionary<int, string> quinielaNames)
    {
        if (!message.Contains(QuinielasToken))
        {
            return message;
        }

        if (!consolidateNames)
        {
            var firstName = userQuinielaIds.Count > 0 ? ResolveName(userQuinielaIds[0], quinielaNames) : string.Empty;
            return message.Replace(QuinielasToken, firstName);
        }

        var muted = userSettings
            .Where(s => userQuinielaIds.Contains(s.QuinielaId) && s.Level == QuinielaNotificationLevels.Muted)
            .Select(s => s.QuinielaId)
            .ToHashSet();

        var shown = userQuinielaIds
            .Where(id => !muted.Contains(id))
            .Select(id => ResolveName(id, quinielaNames))
            .ToList();

        return message.Replace(QuinielasToken, JoinQuinielaNames(shown));
    }

    /// <summary>1 nombre: "A". 2: "A y B". 3 o mas: "A, B y N mas". Un usuario en una sola quiniela nunca ve "y N mas".</summary>
    private static string JoinQuinielaNames(IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return string.Empty;
        }

        if (names.Count == 1)
        {
            return names[0];
        }

        if (names.Count == 2)
        {
            return $"{names[0]} y {names[1]}";
        }

        return $"{names[0]}, {names[1]} y {names.Count - 2} más";
    }

    private static string ResolveName(int quinielaId, IReadOnlyDictionary<int, string> names) =>
        names.TryGetValue(quinielaId, out var name) && !string.IsNullOrEmpty(name) ? name : FallbackQuinielaName;

    /// <summary>Nombre de cada quiniela, una sola consulta por id (tolera que ya no exista la fila).</summary>
    private async Task<Dictionary<int, string>> LoadQuinielaNamesAsync(IEnumerable<int> quinielaIds)
    {
        var names = new Dictionary<int, string>();
        foreach (var quinielaId in quinielaIds.Distinct())
        {
            var name = await GetQuinielaNameAsync(quinielaId);
            if (!string.IsNullOrEmpty(name))
            {
                names[quinielaId] = name;
            }
        }

        return names;
    }

    /// <summary>Ids de quiniela referenciados por los items del resumen: el propio QuinielaId y el DataJson (RESULT).</summary>
    private async Task<Dictionary<int, string>> LoadQuinielaNamesForItemsAsync(IReadOnlyList<NotificationInboxItem> items)
    {
        var ids = new List<int>();
        foreach (var item in items)
        {
            if (item.QuinielaId is { } quinielaId)
            {
                ids.Add(quinielaId);
            }

            if (ReadQuinielaIdFromDataJson(item.DataJson) is { } dataQuinielaId)
            {
                ids.Add(dataQuinielaId);
            }
        }

        return await LoadQuinielaNamesAsync(ids);
    }

    private async Task<string> GetQuinielaNameAsync(int quinielaId)
    {
        var quiniela = await _unitOfWork.Quinielas.GetAsync(quinielaId);
        return quiniela?.Name is { Length: > 0 } name ? name : string.Empty;
    }

    /// <summary>Lee {"quinielaId":N} del DataJson; nulo o invalido no aporta nombre y jamas lanza.</summary>
    private static int? ReadQuinielaIdFromDataJson(string? dataJson)
    {
        if (string.IsNullOrWhiteSpace(dataJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<DigestItemData>(dataJson)?.QuinielaId;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class DigestItemData
    {
        [JsonPropertyName("quinielaId")]
        public int? QuinielaId { get; set; }
    }

    // ---------------------------------------------------------------- Tiempo

    private static DateTime ToLocal(DateTime utc, TimeZoneInfo tz) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), tz);

    private static string ToDateLocal(DateTime utc, TimeZoneInfo tz) =>
        ToLocal(utc, tz).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Evaluacion de un usuario dentro de un despacho.</summary>
    private sealed record UserEvaluation(
        int UserId,
        PolicyDecision Decision,
        string Message,
        string QuinielaLevel,
        IReadOnlyList<int> QuinielaIds);
}
