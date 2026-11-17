using DTO.Providers;

namespace Interface.Providers;

/// <summary>
/// Cliente para consumir datos de series, torneos, llaves y partidos desde un proveedor externo de esports.
/// </summary>
public interface IEsportsProviderClient
{
    /// <summary>Obtiene los partidos modificados dentro del rango UTC especificado.</summary>
    Task<IReadOnlyList<ProviderMatchDto>> GetModifiedMatchesAsync(DateTime sinceUtc, DateTime untilUtc, CancellationToken ct = default);

    /// <summary>Obtiene las etapas (torneos) pertenecientes a una serie del proveedor.</summary>
    Task<IReadOnlyList<ProviderTournamentDto>> GetSerieTournamentsAsync(long serieId, CancellationToken ct = default);

    /// <summary>Obtiene los partidos y relaciones de llave eliminatoria para un torneo del proveedor.</summary>
    Task<IReadOnlyList<ProviderMatchDto>> GetBracketAsync(long tournamentId, CancellationToken ct = default);

    /// <summary>Obtiene la tabla de posiciones de un torneo del proveedor.</summary>
    Task<IReadOnlyList<ProviderStandingDto>> GetStandingsAsync(long tournamentId, CancellationToken ct = default);

    /// <summary>Obtiene las series registradas para una liga del proveedor.</summary>
    Task<IReadOnlyList<ProviderSerieDto>> GetLeagueSeriesAsync(long leagueId, CancellationToken ct = default);

    /// <summary>Obtiene todos los partidos de un torneo del proveedor, paginando resultados.</summary>
    Task<IReadOnlyList<ProviderMatchDto>> GetTournamentMatchesAsync(long tournamentId, CancellationToken ct = default);

    /// <summary>Total de solicitudes HTTP acumuladas por esta instancia, incluidos reintentos.</summary>
    int RequestsUsed { get; }

    /// <summary>Último valor del encabezado <c>X-Rate-Limit-Remaining</c>, o <c>null</c> si aún no hubo respuesta.</summary>
    int? RateLimitRemaining { get; }
}
