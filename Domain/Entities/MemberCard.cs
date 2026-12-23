using Domain.Common;

namespace Domain.Entities;

/// <summary>SPEC-032: copia de una carta en el álbum de un miembro. Una fila por copia; única por (CardPackId, Slot).</summary>
public class MemberCard : BaseAuditableEntity
{
    public int CardPackId { get; set; }
    /// <summary>Posición dentro del sobre, de 1 a 5. La 5 es el espacio de brillo.</summary>
    public int Slot { get; set; }
    public int QuinielaId { get; set; }
    public int MemberId { get; set; }
    /// <summary>Número en CardCatalog (1 a 91).</summary>
    public int CardNumber { get; set; }
    /// <summary>Verdadero si el miembro no tenía ninguna copia de este número al abrir el sobre.</summary>
    public bool IsNew { get; set; }

    public CardPack CardPack { get; set; } = null!;
    public QuinielaMember Member { get; set; } = null!;
}