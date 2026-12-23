using Common;
using DTO.Espn;
using DTO.Season;

namespace Interface.UseCases;

/// <summary>SPEC-033: administración de temporadas desde la app.</summary>
public interface ISeasonAdminApplication
{
    /// <summary>Temporadas activas (de una liga o de todas), con estado y número real de jornadas.</summary>
    Task<Response<IEnumerable<SeasonSummaryDto>>> GetSeasonsAsync(int? leagueId);

    /// <summary>Propuesta de la siguiente temporada de Liga MX. Solo ADMIN del sistema.</summary>
    Task<Response<NextSeasonSuggestionDto>> GetNextSuggestionAsync(int leagueId, int userId);

    /// <summary>Crea la temporada sin marcarla vigente y carga su calendario. Solo ADMIN del sistema.</summary>
    Task<Response<SeasonAdminResultDto>> CreateAsync(CreateSeasonDto request, int userId, CancellationToken ct = default);

    /// <summary>Vuelve a sincronizar el calendario. ADMIN del sistema u OWNER/ADMIN de una quiniela de la liga.</summary>
    Task<Response<SyncResult>> SyncAsync(int seasonId, int userId, CancellationToken ct = default);

    /// <summary>Deja la temporada como única vigente de su liga. Solo ADMIN del sistema.</summary>
    Task<Response<SeasonSummaryDto>> SetCurrentAsync(int seasonId, int userId);

    /// <summary>SPEC-035: true si el usuario está activo y es ADMIN del sistema.</summary>
    Task<bool> IsGlobalAdminAsync(int userId);

    /// <summary>SPEC-035: ADMIN del sistema, u OWNER/ADMIN de una quiniela de la liga de la jornada.</summary>
    Task<bool> CanSyncWeekAsync(int weekId, int userId);
}
