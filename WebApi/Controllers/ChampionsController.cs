using System.Security.Claims;
using DTO.Champions;
using Interface.UseCases;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace WebApi.Controllers;

/// <summary>SPEC-024: Salon de Campeones y copa del campeon de la quiniela. Sin logica: delega en IChampionApplication.</summary>
[Authorize]
[ApiController]
[Route("api")]
public class ChampionsController : ControllerBase
{
    private readonly IChampionApplication _championApplication;

    public ChampionsController(IChampionApplication championApplication)
    {
        _championApplication = championApplication;
    }

    private int GetCurrentUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? User.FindFirst(ClaimTypes.Name)?.Value;
        return int.TryParse(claim, out var id) ? id : 0;
    }

    [HttpGet("champions")]
    public async Task<IActionResult> GetChampionsHall()
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _championApplication.GetChampionsHallAsync(userId);
        if (!response.isSuccess) return BadRequest(response);
        return Ok(response);
    }

    [HttpPut("quinielas/{quinielaId:int}/champion-cup")]
    public async Task<IActionResult> UpdateChampionCup(int quinielaId, [FromBody] UpdateQuinielaCupDto request)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _championApplication.UpdateQuinielaCupAsync(quinielaId, userId, request);
        if (!response.isSuccess) return BadRequest(response);
        return Ok(response);
    }
}
