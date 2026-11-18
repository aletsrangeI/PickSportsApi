using Domain.Common;

namespace Domain.Entities;

/// <summary>SPEC-030: nivel de notificacion de un usuario en una quiniela. UNIQUE(UserId, QuinielaId). Crear con Active = true.</summary>
public class QuinielaNotificationSetting : BaseEntity
{
    public int UserId { get; set; }
    public int QuinielaId { get; set; }
    public string Level { get; set; } = QuinielaNotificationLevels.All;

    public User User { get; set; } = null!;
    public Quiniela Quiniela { get; set; } = null!;
}
