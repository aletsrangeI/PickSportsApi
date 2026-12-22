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

    /// <summary>Nombre al inicio de oración: "La jornada 5", "Los cuartos de final inferior", "La semana 1". Solo lectura.</summary>
    public string DisplayNameSentence
    {
        get
        {
            var name = DisplayName;
            var article = ArticleFor(name);
            return char.ToUpperInvariant(article[0]) + article[1..] + char.ToLowerInvariant(name[0]) + name[1..];
        }
    }

    /// <summary>Artículo que corresponde a un nombre de jornada: "los " para Cuartos y Octavos, "la " en el resto.</summary>
    public static string ArticleFor(string displayName) =>
        PluralNamePrefixes.Any(p => displayName.StartsWith(p, StringComparison.Ordinal))
            ? "los "
            : "la ";

    // Nombres masculinos plurales de eliminatoria ("los cuartos", "los playoffs"); el resto es femenino singular.
    private static readonly string[] PluralNamePrefixes = { "Cuartos", "Octavos", "Dieciseisavos", "Playoffs" };

    /// <summary>
    /// Concordancia con el nombre de la jornada. Devuelve <paramref name="singularFeminine"/> para "la ...",
    /// el masculino singular (terminación -a cambiada por -o) para "el ..." y <paramref name="pluralMasculine"/>
    /// para "los ...". Ej.: Agree("Jornada 5", "bloqueada", "bloqueados") => "bloqueada".
    /// </summary>
    public static string Agree(string displayName, string singularFeminine, string pluralMasculine)
    {
        var article = ArticleFor(displayName);
        return article switch
        {
            "el " => singularFeminine.EndsWith('a') ? singularFeminine[..^1] + "o" : singularFeminine,
            "los " => pluralMasculine,
            _ => singularFeminine
        };
    }

    /// <summary>Concordancia con el nombre de esta jornada. Ver <see cref="Agree(string, string, string)"/>.</summary>
    public string Agree(string singularFeminine, string pluralMasculine) => Agree(DisplayName, singularFeminine, pluralMasculine);

    public Season Season { get; set; } = null!;
    public CompetitionStage? Stage { get; set; }
    public ICollection<Match> Matches { get; set; } = new List<Match>();
    public ICollection<WeeklyAward> WeeklyAwards { get; set; } = new List<WeeklyAward>();
    public ICollection<WeeklyBulletin> WeeklyBulletins { get; set; } = new List<WeeklyBulletin>();
    public ICollection<PickAuditLog> AuditLogs { get; set; } = new List<PickAuditLog>();
}
