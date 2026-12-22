namespace DTO.Providers;

/// <summary>
/// Representación normalizada de un partido entregado por el proveedor de esports.
/// </summary>
public record ProviderMatchDto(
    long Id,
    string Name,
    DateTime? ScheduledAtUtc,
    string Status,
    int NumberOfGames,
    long TournamentId,
    long SerieId,
    long LeagueId,
    IReadOnlyList<ProviderOpponentDto> Opponents,
    IReadOnlyList<ProviderResultDto> Results,
    long? WinnerTeamId,
    IReadOnlyList<ProviderPrevMatchDto> PreviousMatches,
    bool Forfeit,
    DateTime ModifiedAtUtc);

/// <summary>
/// Equipo participante en un partido del proveedor.
/// </summary>
public record ProviderOpponentDto(
    long TeamId,
    string Acronym,
    string Name,
    string? ImageUrl);

/// <summary>
/// Marcador parcial o final de un equipo dentro de la serie del partido.
/// </summary>
public record ProviderResultDto(
    long TeamId,
    int Score);

/// <summary>
/// Referencia a un partido previo en una llave eliminatoria (<c>winner</c> o <c>loser</c>).
/// </summary>
public record ProviderPrevMatchDto(
    long MatchId,
    string Type);
