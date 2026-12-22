using Common;
using DTO.Espn;
using DTO.Season;
using Interface.Persistence;
using Interface.UseCases;

namespace UseCases.Seasons;

/// <summary>SPEC-033: administración de temporadas desde la app.</summary>
public class SeasonAdminApplication : ISeasonAdminApplication
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IEspnSyncService _espnSync;
    private readonly IAppLogger<SeasonAdminApplication> _logger;

    public SeasonAdminApplication(IUnitOfWork unitOfWork, IEspnSyncService espnSync, IAppLogger<SeasonAdminApplication> logger)
    {
        _unitOfWork = unitOfWork;
        _espnSync = espnSync;
        _logger = logger;
    }

    public Task<Response<IEnumerable<SeasonSummaryDto>>> GetSeasonsAsync(int? leagueId) => throw new NotImplementedException();

    public Task<Response<NextSeasonSuggestionDto>> GetNextSuggestionAsync(int leagueId, int userId) => throw new NotImplementedException();

    public Task<Response<SeasonAdminResultDto>> CreateAsync(CreateSeasonDto request, int userId, CancellationToken ct = default) => throw new NotImplementedException();

    public Task<Response<SyncResult>> SyncAsync(int seasonId, int userId, CancellationToken ct = default) => throw new NotImplementedException();

    public Task<Response<SeasonSummaryDto>> SetCurrentAsync(int seasonId, int userId) => throw new NotImplementedException();
}
