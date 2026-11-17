namespace DTO.Providers;

/// <summary>
/// Etapa o torneo de una serie en el proveedor de esports.
/// </summary>
public record ProviderTournamentDto(
    long Id,
    string Name,
    long SerieId,
    bool HasBracket,
    DateTime? BeginAtUtc,
    DateTime? EndAtUtc);

/// <summary>
/// Serie o temporada de una liga en el proveedor de esports.
/// </summary>
public record ProviderSerieDto(
    long Id,
    long LeagueId,
    string FullName,
    int? Year,
    string? Season,
    DateTime? BeginAtUtc,
    DateTime? EndAtUtc);

/// <summary>
/// Posición de un equipo en la tabla de un torneo del proveedor.
/// </summary>
public record ProviderStandingDto(
    int Rank,
    long TeamId,
    string Acronym,
    int Wins,
    int Losses);
