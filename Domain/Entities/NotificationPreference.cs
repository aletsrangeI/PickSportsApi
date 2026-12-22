using Domain.Common;

namespace Domain.Entities;

/// <summary>
/// SPEC-030: preferencias de notificacion de un usuario (0 o 1 fila por usuario).
/// Sin fila se aplica el preset BALANCED por defecto. Crear siempre con Active = true.
/// </summary>
public class NotificationPreference : BaseEntity
{
    public int UserId { get; set; }
    public string Preset { get; set; } = NotificationPresets.Balanced;

    public string ModeDeadline { get; set; } = NotificationModes.Immediate;
    public string ModeWeekOpen { get; set; } = NotificationModes.Immediate;
    public string ModeStandings { get; set; } = NotificationModes.Immediate;
    public string ModeRoundup { get; set; } = NotificationModes.Immediate;
    public string ModeResult { get; set; } = NotificationModes.Digest;
    public string ModeSocial { get; set; } = NotificationModes.Digest;

    public bool QuietHoursEnabled { get; set; } = true;
    /// <summary>Minuto del dia (0-1439), hora de Mexico.</summary>
    public int QuietStartMinute { get; set; } = 23 * 60;
    public int QuietEndMinute { get; set; } = 8 * 60;
    /// <summary>Tope diario de pushes no criticos (1-50).</summary>
    public int DailyCap { get; set; } = 8;
    public int DigestHourMinute { get; set; } = 21 * 60 + 30;

    public User User { get; set; } = null!;
}
