using Domain.Common;

namespace Domain.Entities;

/// <summary>
/// SPEC-024: registro unico de anuncio de campeon por (QuinielaId, SeasonId, Kind).
/// </summary>
public class ChampionAnnouncement : BaseAuditableEntity
{
    public int QuinielaId { get; set; }
    public Quiniela Quiniela { get; set; } = null!;

    public int SeasonId { get; set; }
    public Season Season { get; set; } = null!;

    /// <summary>"DUEL_CHAMPION" o "QUINIELA_CHAMPION".</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>QuinielaMember.Id del campeon anunciado.</summary>
    public int ChampionMemberId { get; set; }
    public QuinielaMember ChampionMember { get; set; } = null!;

    public DateTime AnnouncedAt { get; set; }
    public int Recipients { get; set; }
}
