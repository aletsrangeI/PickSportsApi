using DTO.Espn;

namespace DTO.Season;

/// <summary>SPEC-033: propuesta de la siguiente temporada de una liga.</summary>
public record NextSeasonSuggestionDto(int LeagueId, string Name, int Year, int SeasonType);

/// <summary>SPEC-033: alta de temporada. SeasonType: 1 = Clausura, 2 = Apertura.</summary>
public record CreateSeasonDto(int LeagueId, string Name, int Year, int SeasonType);

/// <summary>SPEC-033: temporada creada y resultado de la carga del calendario.</summary>
public record SeasonAdminResultDto(SeasonSummaryDto Season, int WeeksCount, int MatchesCount, string? Warning);
