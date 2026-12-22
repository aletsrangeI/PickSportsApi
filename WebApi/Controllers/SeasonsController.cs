using System.Security.Claims;
using Common;
using DTO.Espn;
using DTO.Season;
using Interface.Persistence;
using Interface.UseCases;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace WebApi.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class SeasonsController : ControllerBase
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ISeasonAdminApplication _seasonAdmin;

    public SeasonsController(IUnitOfWork unitOfWork, ISeasonAdminApplication seasonAdmin)
    {
        _unitOfWork = unitOfWork;
        _seasonAdmin = seasonAdmin;
    }

    /// <summary>GET /api/seasons — temporadas activas (de una liga o de todas), con estado y jornadas reales.</summary>
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] int? leagueId = null)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _seasonAdmin.GetSeasonsAsync(leagueId);
        return ToActionResult(response);
    }

    /// <summary>GET /api/seasons/next?leagueId= — propuesta de la siguiente temporada de Liga MX. Solo ADMIN.</summary>
    [HttpGet("next")]
    public async Task<IActionResult> GetNext([FromQuery] int leagueId)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _seasonAdmin.GetNextSuggestionAsync(leagueId, userId);
        return ToActionResult(response);
    }

    /// <summary>GET /api/seasons/{id}/weeks — jornadas de una temporada con conteo de partidos.</summary>
    [HttpGet("{id}/weeks")]
    public async Task<IActionResult> GetWeeks(int id)
    {
        var season = await _unitOfWork.Seasons.GetAsync(id);
        var league = season != null ? await _unitOfWork.Leagues.GetAsync(season.LeagueId) : null;
        var maxWeeks = league?.WeeksCount ?? 17;

        // Solo las ligas de ESPN tienen un número fijo de jornadas regulares: para cualquier otro proveedor
        // (por ejemplo, PandaScore) no se recorta el calendario (SPEC-028). Una liga nula conserva el recorte.
        var recortarJornadas = league == null || league.UsesEspn;

        var weeks = (await _unitOfWork.Weeks.GetBySeasonIdAsync(id))
            .Where(w => w.Active && (!recortarJornadas || w.WeekNumber <= maxWeeks))
            .OrderBy(w => w.WeekNumber)
            .ToList();

        var dtos = new List<WeekSummaryDto>();
        foreach (var w in weeks)
        {
            var weekMatches = (await _unitOfWork.Matches.GetByWeekIdAsync(w.Id)).ToList();
            dtos.Add(new WeekSummaryDto
            {
                Id             = w.Id,
                WeekNumber     = w.WeekNumber,
                Name           = w.Name,
                StartDate      = w.StartDate,
                EndDate        = w.EndDate,
                Status         = w.Status,
                MatchesCount   = weekMatches.Count,
                PostponedCount = weekMatches.Count(m => m.StatusState == "postponed")
            });
        }

        return Ok(new Response<IEnumerable<WeekSummaryDto>>
        {
            isSuccess = true,
            Message   = "Jornadas obtenidas.",
            Data      = dtos
        });
    }

    /// <summary>POST /api/seasons — crea la temporada (sin marcarla vigente) y carga su calendario. Solo ADMIN.</summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateSeasonDto request, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _seasonAdmin.CreateAsync(request, userId, ct);
        return ToActionResult(response);
    }

    /// <summary>POST /api/seasons/{id}/sync-full — vuelve a sincronizar el calendario. ADMIN u OWNER/ADMIN de la liga.</summary>
    [HttpPost("{id:int}/sync-full")]
    public async Task<IActionResult> SyncFull(int id, CancellationToken ct)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _seasonAdmin.SyncAsync(id, userId, ct);
        return ToActionResult(response);
    }

    /// <summary>PUT /api/seasons/{id}/current — deja la temporada como única vigente de su liga. Solo ADMIN.</summary>
    [HttpPut("{id:int}/current")]
    public async Task<IActionResult> SetCurrent(int id)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _seasonAdmin.SetCurrentAsync(id, userId);
        return ToActionResult(response);
    }

    private IActionResult ToActionResult<T>(Response<T> response)
        => response.isSuccess ? Ok(response) : BadRequest(response);

    private int GetCurrentUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? User.FindFirst(ClaimTypes.Name)?.Value;
        return int.TryParse(claim, out var id) ? id : 0;
    }
}
