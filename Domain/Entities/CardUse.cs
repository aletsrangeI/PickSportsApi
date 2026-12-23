using Domain.Common;

namespace Domain.Entities;

/// <summary>
/// SPEC-032, entrega 2: uso de una copia en una jornada. Única por copia y por (QuinielaId, MemberId, WeekId).
/// Nunca modifica el Pick: los picks cambiados viven en <see cref="SelectionJson"/> y los puntos en <see cref="Points"/>.
/// </summary>
public class CardUse : BaseAuditableEntity
{
    public int QuinielaId { get; set; }
    public int MemberId { get; set; }
    public int WeekId { get; set; }
    public int MemberCardId { get; set; }
    /// <summary>Clave del efecto en CardCatalog.</summary>
    public string EffectKey { get; set; } = null!;
    /// <summary>Primer partido elegido; null si el efecto es de toda la jornada.</summary>
    public int? MatchId { get; set; }
    /// <summary>Lista de Domain.Cards.CardSelection serializada con CardSelection.Serialize.</summary>
    public string SelectionJson { get; set; } = "[]";
    /// <summary>Lista JSON de textos con lo revelado por un efecto de información; null en los demás.</summary>
    public string? InfoJson { get; set; }
    /// <summary>Distancia con el líder al usarla.</summary>
    public int GapAtUse { get; set; }
    public DateTime UsedAtUtc { get; set; }
    /// <summary>Puntos al calificar la jornada (puede ser negativo). Null = sin calificar. Recalificar lo sobrescribe.</summary>
    public int? Points { get; set; }

    public Quiniela Quiniela { get; set; } = null!;
    public QuinielaMember Member { get; set; } = null!;
    public Week Week { get; set; } = null!;
    public MemberCard MemberCard { get; set; } = null!;
}