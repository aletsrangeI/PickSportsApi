using Domain.Common;
using Domain.Entities;

namespace UseCases.Notifications;

/// <summary>
/// SPEC-030: entrada del motor de politica. Todo llega por parametro (puro): sin IUnitOfWork ni reloj implicito.
/// </summary>
public record PolicyInput(
    string Category,
    bool IsCritical,
    NotificationPreference? Preference,
    string QuinielaLevel,
    bool HasActiveSubscription,
    DateTime NowUtc,
    TimeZoneInfo Tz,
    int PushedTodayCount,
    DateTime? LastPushedSameCategoryUtc);

/// <summary>Decision del motor: NotificationDecisions + NotificationDecisionReasons.</summary>
public record PolicyDecision(string Decision, string Reason);

/// <summary>
/// Motor de politica de notificaciones (spec 3.1-3.4). Puro y estatico: decide por usuario si una
/// notificacion se envia ya, se difiere al resumen o queda solo en bandeja. La PRECEDENCIA de las
/// reglas es parte del contrato: la primera que aplica gana y el orden no es negociable.
/// </summary>
public static class NotificationPolicyEngine
{
    /// <summary>Anti-rafaga: minima separacion entre pushes de la misma categoria para un usuario.</summary>
    public const int BurstWindowMinutes = 30;

    /// <summary>Ventana del resumen: antiguedad minima del item pendiente mas antiguo para enviar el digest.</summary>
    public const int DigestWindowMinutes = 90;

    /// <summary>
    /// Evalua las reglas del spec 3.4 en orden. Preference null se trata como DefaultPreference()
    /// (BALANCED); el preset SILENT gana sobre todo lo demas, incluso sobre un aviso critico.
    /// </summary>
    public static PolicyDecision Decide(PolicyInput input)
    {
        var preference = input.Preference ?? DefaultPreference();

        // Regla 1: preset SILENT -> solo bandeja, sin importar la categoria ni la criticidad.
        if (preference.Preset == NotificationPresets.Silent)
        {
            return new PolicyDecision(NotificationDecisions.InboxOnly, NotificationDecisionReasons.UserSilent);
        }

        // Regla 2: sin suscripcion activa no hay push posible.
        if (!input.HasActiveSubscription)
        {
            return new PolicyDecision(NotificationDecisions.InboxOnly, NotificationDecisionReasons.NoSubscription);
        }

        // Regla 3: nivel por quiniela (MUTED siempre; ESSENTIAL si la categoria no es esencial).
        if (input.QuinielaLevel == QuinielaNotificationLevels.Muted)
        {
            return new PolicyDecision(NotificationDecisions.InboxOnly, NotificationDecisionReasons.QuinielaMuted);
        }

        if (input.QuinielaLevel == QuinielaNotificationLevels.Essential && !IsEssentialCategory(input.Category))
        {
            return new PolicyDecision(NotificationDecisions.InboxOnly, NotificationDecisionReasons.QuinielaEssentialOnly);
        }

        // Regla 4: el modo de la categoria manda sobre la criticidad (INBOX_ONLY nunca se empuja).
        var mode = ModeFor(preference, input.Category);
        if (mode == NotificationModes.InboxOnly)
        {
            return new PolicyDecision(NotificationDecisions.InboxOnly, NotificationDecisionReasons.CategoryInboxOnly);
        }

        // Regla 5: critico (DEADLINE o marcado) pasa por encima de descanso, tope y rafaga.
        if (input.IsCritical || input.Category == NotificationCategories.Deadline)
        {
            return new PolicyDecision(NotificationDecisions.SendNow, NotificationDecisionReasons.Critical);
        }

        // Regla 6: modo DIGEST de la categoria.
        if (mode == NotificationModes.Digest)
        {
            return new PolicyDecision(NotificationDecisions.DeferToDigest, NotificationDecisionReasons.CategoryDigest);
        }

        // Regla 7: horario de descanso (cruza medianoche; el inicio ES descanso, el fin NO).
        if (IsInQuietHours(preference, input.NowUtc, input.Tz))
        {
            return new PolicyDecision(NotificationDecisions.DeferToDigest, NotificationDecisionReasons.QuietHours);
        }

        // Regla 8: tope diario de pushes no criticos. Borde probado: 7 de 8 envia, 8 de 8 difiere.
        if (input.PushedTodayCount >= preference.DailyCap)
        {
            return new PolicyDecision(NotificationDecisions.DeferToDigest, NotificationDecisionReasons.DailyCap);
        }

        // Regla 9: anti-rafaga. Borde probado: a 30:00 exactos NO es rafaga.
        if (input.LastPushedSameCategoryUtc is { } lastPushed
            && input.NowUtc - lastPushed < TimeSpan.FromMinutes(BurstWindowMinutes))
        {
            return new PolicyDecision(NotificationDecisions.DeferToDigest, NotificationDecisionReasons.Burst);
        }

        // Regla 10: sin regla que lo frene, se envia.
        return new PolicyDecision(NotificationDecisions.SendNow, NotificationDecisionReasons.Allowed);
    }

    /// <summary>Preferencia por defecto: preset BALANCED con los valores por defecto de la entidad (UserId = 0, Active = true).</summary>
    public static NotificationPreference DefaultPreference() => new()
    {
        UserId = 0,
        Active = true
    };

    /// <summary>
    /// Devuelve una COPIA con Preset y los 6 modos de la tabla del spec 3.2; jamas muta la original
    /// ni toca descanso, tope ni hora de resumen. CUSTOM o valor desconocido lanza ArgumentException.
    /// </summary>
    public static NotificationPreference ApplyPreset(NotificationPreference p, string preset)
    {
        var (deadline, weekOpen, standings, roundup, result, social) = preset switch
        {
            NotificationPresets.All => (
                NotificationModes.Immediate, NotificationModes.Immediate, NotificationModes.Immediate,
                NotificationModes.Immediate, NotificationModes.Immediate, NotificationModes.Immediate),
            NotificationPresets.Balanced => (
                NotificationModes.Immediate, NotificationModes.Immediate, NotificationModes.Immediate,
                NotificationModes.Immediate, NotificationModes.Digest, NotificationModes.Digest),
            NotificationPresets.Essential => (
                NotificationModes.Immediate, NotificationModes.Immediate, NotificationModes.InboxOnly,
                NotificationModes.InboxOnly, NotificationModes.InboxOnly, NotificationModes.InboxOnly),
            NotificationPresets.Silent => (
                NotificationModes.InboxOnly, NotificationModes.InboxOnly, NotificationModes.InboxOnly,
                NotificationModes.InboxOnly, NotificationModes.InboxOnly, NotificationModes.InboxOnly),
            _ => throw new ArgumentException($"Preset de notificaciones no válido: '{preset}'.", nameof(preset))
        };

        return new NotificationPreference
        {
            Id = p.Id,
            Active = p.Active,
            UserId = p.UserId,
            Preset = preset,
            ModeDeadline = deadline,
            ModeWeekOpen = weekOpen,
            ModeStandings = standings,
            ModeRoundup = roundup,
            ModeResult = result,
            ModeSocial = social,
            QuietHoursEnabled = p.QuietHoursEnabled,
            QuietStartMinute = p.QuietStartMinute,
            QuietEndMinute = p.QuietEndMinute,
            DailyCap = p.DailyCap,
            DigestHourMinute = p.DigestHourMinute
        };
    }

    /// <summary>Modo configurado para la categoria. Categoria desconocida lanza ArgumentException.</summary>
    public static string ModeFor(NotificationPreference p, string category) => category switch
    {
        NotificationCategories.Deadline => p.ModeDeadline,
        NotificationCategories.WeekOpen => p.ModeWeekOpen,
        NotificationCategories.Standings => p.ModeStandings,
        NotificationCategories.Roundup => p.ModeRoundup,
        NotificationCategories.Result => p.ModeResult,
        NotificationCategories.Social => p.ModeSocial,
        _ => throw new ArgumentException($"Categoría de notificación no válida: '{category}'.", nameof(category))
    };

    /// <summary>
    /// True si nowUtc cae dentro del descanso en hora local (tz). start == end deja el descanso
    /// desactivado de facto. El minuto de inicio ES descanso; el de fin NO.
    /// </summary>
    public static bool IsInQuietHours(NotificationPreference p, DateTime nowUtc, TimeZoneInfo tz)
    {
        if (!p.QuietHoursEnabled || p.QuietStartMinute == p.QuietEndMinute)
        {
            return false;
        }

        var localMinute = (int)TimeZoneInfo
            .ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), tz)
            .TimeOfDay.TotalMinutes;

        return p.QuietStartMinute < p.QuietEndMinute
            ? p.QuietStartMinute <= localMinute && localMinute < p.QuietEndMinute
            : p.QuietStartMinute <= localMinute || localMinute < p.QuietEndMinute;
    }

    /// <summary>Proximo instante UTC en que termina el descanso a partir de nowUtc; nowUtc si no esta en descanso.</summary>
    public static DateTime NextQuietEndUtc(NotificationPreference p, DateTime nowUtc, TimeZoneInfo tz)
    {
        if (!IsInQuietHours(p, nowUtc, tz))
        {
            return nowUtc;
        }

        var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), tz);
        var endLocal = localNow.Date.AddMinutes(p.QuietEndMinute);
        if (endLocal <= localNow)
        {
            endLocal = endLocal.AddDays(1);
        }

        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(endLocal, DateTimeKind.Unspecified), tz);
    }

    private static bool IsEssentialCategory(string category) =>
        category == NotificationCategories.Deadline || category == NotificationCategories.WeekOpen;
}
