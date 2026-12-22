using Domain.Common;
using DTO.Providers;
using Interface.Persistence;
using Interface.Providers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace WebApi.Controllers;

/// <summary>
/// Endpoints administrativos para ejecutar y monitorear la sincronización con proveedores externos de esports.
/// </summary>
[Authorize(Roles = "ADMIN")]
[ApiController]
[Route("api/admin/provider-sync")]
public class AdminProviderSyncController : ControllerBase
{
    private const string PandaScoreProvider = ProviderCodes.PandaScore;

    private readonly IProviderSyncService _syncService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IEsportsProviderClient _providerClient;

    public AdminProviderSyncController(
        IProviderSyncService syncService,
        IUnitOfWork unitOfWork,
        IEsportsProviderClient providerClient)
    {
        _syncService = syncService;
        _unitOfWork = unitOfWork;
        _providerClient = providerClient;
    }

    /// <summary>POST /api/admin/provider-sync/run — ejecuta la sincronización delta global.</summary>
    [HttpPost("run")]
    public async Task<ActionResult<ProviderSyncResultDto>> Run(CancellationToken ct)
    {
        var result = await _syncService.SyncDeltaAsync(ct);
        return Ok(result);
    }

    /// <summary>POST /api/admin/provider-sync/discover — descubre nuevas series de las ligas habilitadas.</summary>
    [HttpPost("discover")]
    public async Task<IActionResult> Discover(CancellationToken ct)
    {
        var seasonsCreated = await _syncService.DiscoverNewSeriesAsync(ct);
        return Ok(new { seasonsCreated });
    }

    /// <summary>GET /api/admin/provider-sync/status — obtiene el estado actual de sincronización de PandaScore.</summary>
    [HttpGet("status")]
    public async Task<IActionResult> GetStatus()
    {
        var state = await _unitOfWork.ProviderSyncStates.GetAsync(PandaScoreProvider);
        return Ok(new
        {
            lastModifiedCutoffUtc = state?.LastModifiedCutoffUtc,
            lastRunUtc = state?.LastRunUtc,
            lastError = state?.LastError,
            rateLimitRemaining = _providerClient.RateLimitRemaining
        });
    }
}
