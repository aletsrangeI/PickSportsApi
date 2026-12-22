using Domain.Common;

namespace Domain.Entities;

/// <summary>
/// SPEC-030: bandeja in-app. Toda notificacion deja un item, se haya empujado o no.
/// Crear siempre con Active = true.
/// </summary>
public class NotificationInboxItem : BaseEntity
{
    public int UserId { get; set; }
    /// <summary>NotificationCategories.</summary>
    public string Category { get; set; } = null!;
    /// <summary>Clave de consolidacion (max 120), ej. "WEEK_OPEN:w123".</summary>
    public string GroupKey { get; set; } = null!;
    /// <summary>Null cuando el item agrupa varias quinielas (ver QuinielaIdsCsv).</summary>
    public int? QuinielaId { get; set; }
    public string QuinielaIdsCsv { get; set; } = string.Empty;
    public string Title { get; set; } = null!;
    public string Message { get; set; } = null!;
    public string? Url { get; set; }
    /// <summary>Detalle estructurado (RESULT: {"matchId":..,"quinielaId":..,"isHit":true,"score":".."}).</summary>
    public string? DataJson { get; set; }
    /// <summary>NotificationPushStates.</summary>
    public string PushState { get; set; } = NotificationPushStates.InboxOnly;
    /// <summary>NotificationDecisionReasons.</summary>
    public string DecisionReason { get; set; } = null!;
    public DateTime CreatedUtc { get; set; }
    public DateTime? PushedUtc { get; set; }
    public DateTime? ReadUtc { get; set; }
    /// <summary>yyyy-MM-dd en hora de Mexico.</summary>
    public string DateLocal { get; set; } = null!;

    public User User { get; set; } = null!;
}
