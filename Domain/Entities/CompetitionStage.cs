using Domain.Common;

namespace Domain.Entities;

/// <summary>
/// Representa una etapa o torneo dentro de una temporada proveniente de un proveedor externo.
/// </summary>
public class CompetitionStage : BaseAuditableEntity
{
    public CompetitionStage()
    {
        Active = true;
    }

    public int SeasonId { get; set; }
    /// <summary>Identificador del torneo en el proveedor externo.</summary>
    public long ProviderTournamentId { get; set; }
    public string Name { get; set; } = null!;
    /// <summary>Tipo de etapa según las constantes de <see cref="StageKinds"/>.</summary>
    public string Kind { get; set; } = null!;
    /// <summary>Orden cronológico de la etapa dentro de la temporada.</summary>
    public int Order { get; set; }
    /// <summary>Fecha y hora UTC del primer partido de la etapa.</summary>
    public DateTime? FirstMatchUtc { get; set; }
    /// <summary>Fecha y hora UTC del último partido de la etapa.</summary>
    public DateTime? LastMatchUtc { get; set; }
    /// <summary>Indica si el proveedor reporta una llave eliminatoria para esta etapa.</summary>
    public bool HasBracket { get; set; }

    public Season Season { get; set; } = null!;
    public ICollection<Week> Weeks { get; set; } = new List<Week>();
}
