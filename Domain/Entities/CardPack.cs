using Domain.Common;

namespace Domain.Entities;

/// <summary>SPEC-032: sobre ganado por llenar a mano toda la jornada. Único por (QuinielaId, MemberId, WeekId, Kind).</summary>
public class CardPack : BaseAuditableEntity
{
    public int QuinielaId { get; set; }
    public int MemberId { get; set; }
    public int WeekId { get; set; }
    public string SetCode { get; set; } = null!;
    /// <summary>WEEK (jornada llena a mano) o MVP (premio de «Figura de la jornada»).</summary>
    public string Kind { get; set; } = KindWeek;

    public const string KindWeek = "WEEK";
    public const string KindMvp = "MVP";

    /// <summary>Null = sobre sin abrir. Su contenido se genera una sola vez, al abrirlo.</summary>
    public DateTime? OpenedAt { get; set; }

    public Quiniela Quiniela { get; set; } = null!;
    public QuinielaMember Member { get; set; } = null!;
    public Week Week { get; set; } = null!;
    public ICollection<MemberCard> Cards { get; set; } = new List<MemberCard>();
}