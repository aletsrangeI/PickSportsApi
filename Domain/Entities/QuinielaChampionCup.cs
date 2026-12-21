using Domain.Common;

namespace Domain.Entities;

/// <summary>
/// SPEC-024: copa y castigo definidos por el campeon de la quiniela de una temporada.
/// Indice unico (QuinielaId, SeasonId).
/// </summary>
public class QuinielaChampionCup : BaseAuditableEntity
{
    public int QuinielaId { get; set; }
    public Quiniela Quiniela { get; set; } = null!;

    public int SeasonId { get; set; }
    public Season Season { get; set; } = null!;

    public string? CupName { get; set; }
    public string? PunishmentText { get; set; }
}
