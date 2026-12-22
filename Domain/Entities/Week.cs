using Domain.Common;

namespace Domain.Entities;

public class Week : BaseAuditableEntity
{
    public int SeasonId { get; set; }
    public int WeekNumber { get; set; }
    public string Name { get; set; } = null!;
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public string Status { get; set; } = "DRAFT"; // DRAFT, PUBLISHED, LOCKED, SCORED
    public DateTime? FirstGameUtc { get; set; }
    public DateTime? PublishedAt { get; set; }
    public DateTime? LockedAt { get; set; }
    public DateTime? ScoredAt { get; set; }
    /// <summary>Identificador opcional de la etapa de competición a la que pertenece la jornada.</summary>
    public int? StageId { get; set; }
    /// <summary>Etiqueta descriptiva de la jornada (por ejemplo, "Semana 1" o "Semifinal superior").</summary>
    public string? Label { get; set; }

    /// <summary>
    /// Nombre que ve el usuario. En jornadas de etapa (PandaScore) usa <see cref="Name"/> ("Semana 1", "Cuartos de final inferior");
    /// en el resto (ESPN) conserva "Jornada {WeekNumber}". Solo lectura: EF no la mapea.
    /// </summary>
    public string DisplayName =>
        StageId.HasValue && !string.IsNullOrWhiteSpace(Name)
            ? Name
            : $"Jornada {WeekNumber}";

    /// <summary>Nombre precedido de su artículo: "la Jornada 7", "los Cuartos de final inferior". Solo lectura.</summary>
    public string DisplayNameWithArticle => ArticleFor(DisplayName) + DisplayName;

    /// <summary>Artículo que corresponde a un nombre de jornada: "los " para Cuartos y Octavos, "la " en el resto.</summary>
    public static string ArticleFor(string displayName) =>
        displayName.StartsWith("Cuartos", StringComparison.Ordinal) || displayName.StartsWith("Octavos", StringComparison.Ordinal)
            ? "los "
            : "la ";

    public Season Season { get; set; } = null!;
    public CompetitionStage? Stage { get; set; }
    public ICollection<Match> Matches { get; set; } = new List<Match>();
    public ICollection<WeeklyAward> WeeklyAwards { get; set; } = new List<WeeklyAward>();
    public ICollection<WeeklyBulletin> WeeklyBulletins { get; set; } = new List<WeeklyBulletin>();
    public ICollection<PickAuditLog> AuditLogs { get; set; } = new List<PickAuditLog>();
}
