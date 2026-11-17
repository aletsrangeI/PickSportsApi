using Domain.Common;

namespace Domain.Entities;

public class League : BaseAuditableEntity
{
    public int SportId { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string? Country { get; set; }
    public string? LogoUrl { get; set; }
    public string EspnApiPath { get; set; } = null!;
    /// <summary>Número esperado de jornadas en la temporada (usado en fallback L3).</summary>
    public int WeeksCount { get; set; } = 17;
    /// <summary>Duración de cada jornada en días (usado en fallback L3).</summary>
    public int WeekDurationDays { get; set; } = 7;
    /// <summary>Clave del deporte para construir URLs ESPN: "soccer" | "football".</summary>
    public string SportKey { get; set; } = "soccer";
    /// <summary>Proveedor de datos de la liga (por ejemplo, "ESPN" o "PANDASCORE").</summary>
    public string Provider { get; set; } = ProviderCodes.Espn;
    /// <summary>Identificador de la liga en el proveedor externo, cuando aplica.</summary>
    public long? ProviderLeagueId { get; set; }

    /// <summary>Formato de eliminatoria del Pick'em (SPEC-027): "FMF_LIGUILLA", "NHL_BEST_OF_7", "NFL_RESEEDED_SINGLE_GAME", "UEFA_TWO_LEG". Null = la liga no tiene Pick'em.</summary>
    public string? KnockoutFormatCode { get; set; }

    /// <summary>
    /// Verdadera cuando la liga se sincroniza con ESPN: su <see cref="Provider"/> es nulo, vacío o "ESPN"
    /// (sin distinguir mayúsculas). Propiedad calculada de solo lectura: EF no la mapea por convención.
    /// </summary>
    public bool UsesEspn =>
        string.IsNullOrWhiteSpace(Provider) ||
        string.Equals(Provider, ProviderCodes.Espn, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Indica si la jornada pertenece a la fase final (Liguilla/Playoffs): su número supera las jornadas regulares.
    /// Las quinielas de temporada regular no publican, autollenan ni califican estas jornadas (SPEC-020).
    /// Las ligas de proveedor (por ejemplo, PandaScore) no tienen un número fijo de jornadas: su fase final
    /// se decide por <c>Week.Stage.Kind</c>, así que este método siempre devuelve false para ellas.
    /// </summary>
    public bool IsPlayoffWeek(int weekNumber) =>
        UsesEspn && WeeksCount > 0 && weekNumber > WeeksCount;

    public Sport Sport { get; set; } = null!;
    public ICollection<Team> Teams { get; set; } = new List<Team>();
    public ICollection<Season> Seasons { get; set; } = new List<Season>();
    public ICollection<Quiniela> Quinielas { get; set; } = new List<Quiniela>();
}
